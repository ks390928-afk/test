using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core
{
    /// <summary>
    /// 레이어 규칙에 걸리지 않은 직선들 중 "평행한 두 선(간격 = 벽 두께)"을 찾아 벽으로 추정한다.
    /// </summary>
    public static class WallDetector
    {
        struct S { public int Id; public double D, T0, T1; }

        /// <param name="segs">후보 선분 (mm)</param>
        /// <returns>추정 벽 (mm 좌표의 방향 사각형)</returns>
        public static List<OrientedRect> Detect(List<Seg> segs, double minT, double maxT, double minOverlap, List<(int a, int b)> pairs = null)
        {
            var result = new List<OrientedRect>();
            const double BucketDeg = 1.0;
            int nb = (int)(180 / BucketDeg);
            var buckets = new Dictionary<int, List<int>>();

            // 1) 방향(0~180도)별로 분류. 경계 근처는 이웃 버킷에도 넣는다
            for (int i = 0; i < segs.Count; i++)
            {
                var v = segs[i].B - segs[i].A;
                double ang = Math.Atan2(v.Y, v.X) * 180 / Math.PI;
                if (ang < 0) ang += 180; if (ang >= 180) ang -= 180;
                double f = ang / BucketDeg;
                int k = (int)Math.Floor(f) % nb;
                Put(buckets, k, i);
                double frac = f - Math.Floor(f);
                if (frac < 0.3) Put(buckets, (k - 1 + nb) % nb, i);
                else if (frac > 0.7) Put(buckets, (k + 1) % nb, i);
            }

            var done = new HashSet<long>();
            foreach (var kv in buckets)
            {
                // 기준 방향 = 버킷 안 선들의 실제 방향 (길이 가중 평균). 버킷 중심 각 (x.5°) 을 쓰면 벽이 0.5° 기울고
                // 같은 직선 위의 먼 선끼리도 간격이 생겨 가짜 벽이 됨
                double c0 = (kv.Key + 0.5) * BucketDeg * Math.PI / 180;
                var cdir = new Vec2(Math.Cos(c0), Math.Sin(c0));
                var sum = new Vec2(0, 0);
                foreach (int id in kv.Value) sum = sum + Aligned(segs[id], cdir);
                var dir = sum.Length > 1e-9 ? sum * (1 / sum.Length) : cdir;
                var nrm = new Vec2(-dir.Y, dir.X);

                // 2) 법선 방향 거리(D)와 진행 방향 구간(T0~T1)
                var list = new List<S>(kv.Value.Count);
                foreach (int id in kv.Value)
                {
                    var a = segs[id].A; var b = segs[id].B;
                    double ta = Vec2.Dot(a, dir), tb = Vec2.Dot(b, dir);
                    list.Add(new S { Id = id, D = (Vec2.Dot(a, nrm) + Vec2.Dot(b, nrm)) * 0.5, T0 = Math.Min(ta, tb), T1 = Math.Max(ta, tb) });
                }
                list.Sort((x, y) => x.D.CompareTo(y.D));

                // 3) 각 선마다 위쪽으로 가장 가까운 평행선(겹침 있는)을 찾아 벽 생성
                for (int i = 0; i < list.Count; i++)
                {
                    var si = list[i];
                    double best = double.MaxValue;
                    int scanned = 0;
                    for (int j = i + 1; j < list.Count && list[j].D - si.D <= maxT && scanned < 300; j++, scanned++)
                    {
                        double gap = list[j].D - si.D;
                        if (gap < minT) continue;
                        if (Overlap(si, list[j]) >= minOverlap) { best = gap; break; }
                    }
                    if (best == double.MaxValue) continue;
                    // 같은 간격(±20mm)의 선은 모두 짝으로 (문 등으로 끊긴 벽)
                    for (int j = i + 1; j < list.Count && list[j].D - si.D <= best + 20; j++)
                    {
                        var sj = list[j];
                        double gap = sj.D - si.D;
                        if (gap < best - 20) continue;
                        double t0 = Math.Max(si.T0, sj.T0), t1 = Math.Min(si.T1, sj.T1);
                        if (t1 - t0 < minOverlap) continue;
                        long key = Math.Min(si.Id, sj.Id) * 10000000L + Math.Max(si.Id, sj.Id);
                        if (!done.Add(key)) continue;
                        // 벽 방향 = 두 선의 실제 방향 (길이 가중 평균) → 두께·중심선을 그 방향으로 다시 잼
                        var pd = Aligned(segs[si.Id], dir) + Aligned(segs[sj.Id], dir);
                        var wd = pd.Length > 1e-9 ? pd * (1 / pd.Length) : dir;
                        var wn = new Vec2(-wd.Y, wd.X);
                        var a = Measure(segs[si.Id], wd, wn); var b = Measure(segs[sj.Id], wd, wn);
                        double wt0 = Math.Max(a.T0, b.T0), wt1 = Math.Min(a.T1, b.T1), wgap = Math.Abs(b.D - a.D);
                        if (wt1 - wt0 < minOverlap || wgap < minT - 1 || wgap > maxT + 1) continue;
                        double dm = (a.D + b.D) * 0.5, tm = (wt0 + wt1) * 0.5;
                        result.Add(new OrientedRect
                        {
                            Center = wd * tm + wn * dm,
                            Width = wt1 - wt0, Depth = wgap, Rotation = Math.Atan2(wd.Y, wd.X),
                        });
                        pairs?.Add((si.Id, sj.Id));
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// 벽 레이어의 선을 두 선 → 벽 1개 (실제 두께) 로 묶고, 짝이 없는 부분 (minRest 이상) 은 따로 돌려준다.
        /// wallSeg / restSeg 를 주면 벽·나머지 조각마다 원래 선 번호를 채운다 (출처 레이어 표시용).
        /// </summary>
        public static (List<OrientedRect> walls, List<(Vec2 a, Vec2 b)> rest) PairLines(List<Seg> segs, double minT, double maxT, double minOverlap, double minRest = 200,
                                                                                       List<int> wallSeg = null, List<int> restSeg = null)
        {
            var pairs = new List<(int a, int b)>();
            var walls = Detect(segs, minT, maxT, minOverlap, pairs);
            if (wallSeg != null) foreach (var pr in pairs) wallSeg.Add(pr.a);
            // 선마다 짝으로 덮인 구간 (벽 사각형의 진행 방향 구간)
            var cover = new Dictionary<int, List<OrientedRect>>();
            for (int k = 0; k < walls.Count; k++)
                foreach (int id in new[] { pairs[k].a, pairs[k].b })
                {
                    if (!cover.TryGetValue(id, out var l)) cover[id] = l = new List<OrientedRect>();
                    l.Add(walls[k]);
                }
            var rest = new List<(Vec2, Vec2)>();
            for (int i = 0; i < segs.Count; i++)
            {
                var a = segs[i].A; var b = segs[i].B;
                if (!cover.TryGetValue(i, out var cl)) { rest.Add((a, b)); restSeg?.Add(i); continue; }
                double len = (b - a).Length;
                if (len < 1e-9) continue;
                var u = (b - a) * (1 / len);
                // 덮인 구간 (이 선의 0~len 좌표)
                var iv = new List<(double s0, double s1)>();
                foreach (var w in cl)
                {
                    var dir = new Vec2(Math.Cos(w.Rotation), Math.Sin(w.Rotation));
                    var p0 = w.Center - dir * (w.Width * 0.5); var p1 = w.Center + dir * (w.Width * 0.5);
                    double s0 = Vec2.Dot(p0 - a, u), s1 = Vec2.Dot(p1 - a, u);
                    iv.Add((Math.Max(0, Math.Min(s0, s1)), Math.Min(len, Math.Max(s0, s1))));
                }
                iv.Sort((x, y) => x.s0.CompareTo(y.s0));
                double cur = 0;
                foreach (var (s0, s1) in iv)
                {
                    if (s0 - cur >= minRest) { rest.Add((a + u * cur, a + u * s0)); restSeg?.Add(i); }
                    cur = Math.Max(cur, s1);
                }
                if (len - cur >= minRest) { rest.Add((a + u * cur, b)); restSeg?.Add(i); }
            }
            return (walls, rest);
        }

        /// <summary>선분 방향 × 길이 (ref 와 같은 쪽을 보게 뒤집음)</summary>
        static Vec2 Aligned(Seg g, Vec2 refDir)
        {
            var v = g.B - g.A;
            return Vec2.Dot(v, refDir) < 0 ? v * -1 : v;
        }

        /// <summary>선분의 법선 방향 거리 (가운데) 와 진행 방향 구간</summary>
        static S Measure(Seg g, Vec2 dir, Vec2 nrm)
        {
            double ta = Vec2.Dot(g.A, dir), tb = Vec2.Dot(g.B, dir);
            return new S { D = (Vec2.Dot(g.A, nrm) + Vec2.Dot(g.B, nrm)) * 0.5, T0 = Math.Min(ta, tb), T1 = Math.Max(ta, tb) };
        }

        static double Overlap(S a, S b) => Math.Min(a.T1, b.T1) - Math.Max(a.T0, b.T0);

        static void Put(Dictionary<int, List<int>> d, int k, int i)
        {
            if (!d.TryGetValue(k, out var l)) d[k] = l = new List<int>();
            l.Add(i);
        }
    }
}
