using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DxfViewer.Web
{
    /// <summary>
    /// Web 판: 서버 (ASP.NET Core) 가 도면을 읽고 인식 (Core 공유), 브라우저 (three.js) 가 3D 표시
    /// 실행: dotnet run --project WebApp/DxfViewer.Web  → http://localhost:5080
    /// </summary>
    public static class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
            // 큰 도면 (수백 MB) 업로드 허용
            builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = null);
            // 주소 지정이 없으면 이 PC 에서만 접속 (다른 PC 에서 쓰려면 --urls http://0.0.0.0:5080)
            if (string.IsNullOrEmpty(builder.Configuration["urls"]) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
                builder.WebHost.UseUrls("http://localhost:5080");
            builder.Services.AddResponseCompression(o =>
            {
                o.EnableForHttps = true;
                o.Providers.Add<GzipCompressionProvider>();
                o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[] { "application/json" });
            });

            var app = builder.Build();
            app.UseResponseCompression();
            app.UseDefaultFiles();
            app.UseStaticFiles();
            Api.Map(app, new SessionStore());

            // Windows 에서 실행하면 브라우저를 자동으로 연다 (NOBROWSER=1 이면 열지 않음)
            app.Lifetime.ApplicationStarted.Register(() =>
            {
                var url = app.Urls.FirstOrDefault()?.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost");
                Console.WriteLine($"DXF / DWG 3D 뷰어 (Web): {url}");
                if (url == null || Environment.GetEnvironmentVariable("NOBROWSER") == "1" || !RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { /* 브라우저 실행 실패는 무시 */ }
            });
            app.Run();
        }
    }
}
