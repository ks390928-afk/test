using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Server.IIS;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace DxfViewer.Web
{
    /// <summary>
    /// Web 판: 서버 (ASP.NET Core) 가 도면을 읽고 인식 (Core 공유), 브라우저 (three.js) 가 3D 표시
    /// 실행: dotnet run --project WebApp/DxfViewer.Web  → http://localhost:5080
    /// 서버 기: LayoutConverter.Web.exe --urls http://0.0.0.0:5080 (Windows 서비스 / Linux systemd 로도 실행 가능, README 참조)
    /// </summary>
    public static class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
            // Windows 서비스 / Linux systemd 로 실행된 경우 그에 맞게 동작 (아니면 아무 일도 안 함)
            builder.Host.UseWindowsService(o => o.ServiceName = "LayoutConverterWeb");
            builder.Host.UseSystemd();
            // 큰 도면 (수백 MB) 업로드 허용 (Kestrel / IIS)
            builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = null);
            builder.Services.Configure<IISServerOptions>(o => o.MaxRequestBodySize = null);
            // 주소 지정 (--urls 또는 ASPNETCORE_URLS) 이 없으면 이 PC 에서만 접속
            if (string.IsNullOrEmpty(builder.Configuration["urls"]) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
                builder.WebHost.UseUrls("http://localhost:5080");
            builder.Services.AddResponseCompression(o =>
            {
                o.EnableForHttps = true;
                o.Providers.Add<GzipCompressionProvider>();
                o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[] { "application/json" });
            });

            var app = builder.Build();
            // 서버 설정: appsettings.json 의 "LayoutConverter" (이름 바꾸기 전 "DxfViewer" 도 읽음)
            var section = app.Configuration.GetSection("LayoutConverter");
            if (!section.Exists()) section = app.Configuration.GetSection("DxfViewer");
            var store = new SessionStore(SessionOptions.From(section));
            app.UseResponseCompression();
            app.UseDefaultFiles();
            // 업데이트 후 그냥 새로 고침해도 새 스크립트를 쓰도록: 매번 서버에 확인 (안 바뀌었으면 304 라 가벼움)
            // .txt (라이선스 고지) 는 UTF-8 로 (한글이 깨지지 않게)
            var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
            types.Mappings[".txt"] = "text/plain; charset=utf-8";
            app.UseStaticFiles(new StaticFileOptions
            {
                ContentTypeProvider = types,
                OnPrepareResponse = ctx => ctx.Context.Response.Headers["Cache-Control"] = "no-cache",
            });
            Api.Map(app, store);
            Api.MapInsight(app, store);

            app.Lifetime.ApplicationStarted.Register(() =>
            {
                var url = app.Urls.FirstOrDefault();
                Console.WriteLine($"Layout Converter (Web): {url?.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost")}");
                if (ShouldOpenBrowser(url))
                    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { /* 브라우저 실행 실패는 무시 */ }
            });
            app.Run();
        }

        /// <summary>
        /// 이 PC 에서 직접 실행했을 때만 브라우저를 자동으로 연다.
        /// 서비스·서버용 주소 (0.0.0.0 등)·NOBROWSER=1·Windows 이외에서는 열지 않음
        /// </summary>
        static bool ShouldOpenBrowser(string url)
        {
            if (url == null || Environment.GetEnvironmentVariable("NOBROWSER") == "1") return false;
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || WindowsServiceHelpers.IsWindowsService() || !Environment.UserInteractive) return false;
            var host = new Uri(url).Host;
            return host == "localhost" || host == "127.0.0.1";
        }
    }
}
