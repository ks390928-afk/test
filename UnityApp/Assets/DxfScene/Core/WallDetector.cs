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
        public static List<OrientedRect> Detect(List<Seg> segs, double minT, double maxT, double minOverlap)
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
                double ang = (kv.Key + 0.5) * BucketDeg * Math.PI / 180;
                var dir = new Vec2(Math.Cos(ang), Math.Sin(ang));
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
                        double dm = (si.D + sj.D) * 0.5, tm = (t0 + t1) * 0.5;
                        result.Add(new OrientedRect
                        {
                            Center = dir * tm + nrm * dm,
                            Width = t1 - t0, Depth = gap, Rotation = ang,
                        });
                    }
                }
            }
            return result;
        }

        static double Overlap(S a, S b) => Math.Min(a.T1, b.T1) - Math.Max(a.T0, b.T0);

        static void Put(Dictionary<int, List<int>> d, int k, int i)
        {
            if (!d.TryGetValue(k, out var l)) d[k] = l = new List<int>();
            l.Add(i);
        }
    }
}
