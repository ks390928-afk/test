using System;
using System.Collections.Generic;
using System.Linq;

namespace DxfScene.Core.Export
{
    /// <summary>컨베이어 경로 (m)</summary>
    public class ConveyorPath
    {
        public List<Vec2> Points = new List<Vec2>();
        public double Width;
        public double Length;
    }

    /// <summary>
    /// 컨베이어 영역(축 정렬 사각형)들을 중심선 경로로 바꾼다.
    /// Dxf2Json (frontend/src/conveyorLayout.ts) 과 같은 알고리즘.
    /// </summary>
    public static class ConveyorLayout
    {
        const double GeometryTolerance = 1e-8;
        const double NodeTolerance = 0.01;
        static readonly double ParallelSin = Math.Sin(Math.PI / 36); // 5도

        class Segment
        {
            public Vec2 Start, End;
            public double Width;
            public Bounds2 Bounds;
            public List<Vec2> SplitPoints = new List<Vec2>();
        }

        class Edge { public int StartNode, EndNode; public double Width; }

        class WorkPath
        {
            public List<Vec2> Points;
            public List<int> NodeIds;
            public double Width, Length;
        }

        static double Dist(Vec2 a, Vec2 b) => (a - b).Length;

        static bool PointOnSegment(Vec2 p, Vec2 s, Vec2 e)
        {
            var d = e - s; var o = p - s;
            if (Math.Abs(Vec2.Cross(d, o)) > GeometryTolerance) return false;
            double proj = Vec2.Dot(o, d);
            return proj >= -GeometryTolerance && proj <= Vec2.Dot(d, d) + GeometryTolerance;
        }

        static Vec2 ClosestPointOnSegment(Vec2 p, Vec2 s, Vec2 e)
        {
            var d = e - s;
            double len2 = Vec2.Dot(d, d);
            double r = Math.Max(0, Math.Min(1, Vec2.Dot(p - s, d) / len2));
            return s + d * r;
        }

        // 내부가 겹치는지 (변만 닿는 경우 제외)
        static bool RegionsOverlap(Bounds2 a, Bounds2 b) =>
            Math.Min(a.MaxX, b.MaxX) > Math.Max(a.MinX, b.MinX) &&
            Math.Min(a.MaxY, b.MaxY) > Math.Max(a.MinY, b.MinY);

        static Segment MergeParallelSegments(Segment l, Segment r)
        {
            if (!RegionsOverlap(l.Bounds, r.Bounds)) return null;
            var ld = l.End - l.Start;
            var axis = ld * (1 / ld.Length);
            var normal = new Vec2(-axis.Y, axis.X);
            var rd = r.End - r.Start;
            var raxis = rd * (1 / rd.Length);
            if (Math.Abs(Vec2.Cross(axis, raxis)) > 1e-4) return null;

            double[] lp = { Vec2.Dot(l.Start, axis), Vec2.Dot(l.End, axis) }; Array.Sort(lp);
            double[] rp = { Vec2.Dot(r.Start, axis), Vec2.Dot(r.End, axis) }; Array.Sort(rp);
            if (Math.Min(lp[1], rp[1]) < Math.Max(lp[0], rp[0])) return null;

            double lo = (Vec2.Dot(l.Start, normal) + Vec2.Dot(l.End, normal)) / 2;
            double ro = (Vec2.Dot(r.Start, normal) + Vec2.Dot(r.End, normal)) / 2;
            if (Math.Abs(lo - ro) > (l.Width + r.Width) / 2) return null;

            double minP = Math.Min(lp[0], rp[0]), maxP = Math.Max(lp[1], rp[1]);
            double off = (lo + ro) / 2;
            Vec2 At(double p) => axis * p + normal * off;
            var b = l.Bounds; b.Add(r.Bounds);
            return new Segment
            {
                Start = At(minP), End = At(maxP), Width = Math.Max(l.Width, r.Width), Bounds = b,
                SplitPoints = new List<Vec2> { At(minP), At(maxP) },
            };
        }

        static void AddSegmentIntersections(Segment l, Segment r)
        {
            var ld = l.End - l.Start;
            var rd = r.End - r.Start;
            var off = r.Start - l.Start;
            double den = Vec2.Cross(ld, rd);
            if (Math.Abs(den) > GeometryTolerance)
            {
                double lt = Vec2.Cross(off, rd) / den;
                double rt = Vec2.Cross(off, ld) / den;
                if (lt >= -GeometryTolerance && lt <= 1 + GeometryTolerance &&
                    rt >= -GeometryTolerance && rt <= 1 + GeometryTolerance)
                {
                    var p = l.Start + ld * lt;
                    l.SplitPoints.Add(p);
                    r.SplitPoints.Add(p);
                }
                return;
            }
            if (Math.Abs(Vec2.Cross(off, ld)) > GeometryTolerance) return;
            void AddCollinear(Vec2 p, Segment s) { if (PointOnSegment(p, s.Start, s.End)) s.SplitPoints.Add(p); }
            AddCollinear(l.Start, r);
            AddCollinear(l.End, r);
            AddCollinear(r.Start, l);
            AddCollinear(r.End, l);
        }

        /// <summary>영역 → 중심선 경로 그래프 → 경로 목록</summary>
        public static List<ConveyorPath> BuildPaths(IList<Bounds2> boundsList, double maxWidth = 1, double tBranchMinLength = 1)
        {
            var segs = new List<Segment>();
            foreach (var b in boundsList)
            {
                double w = Math.Max(0, b.MaxX - b.MinX), h = Math.Max(0, b.MaxY - b.MinY);
                if (w <= GeometryTolerance || h <= GeometryTolerance) continue;
                double cx = (b.MinX + b.MaxX) / 2, cy = (b.MinY + b.MaxY) / 2;
                bool horizontal = w >= h;
                var s = horizontal ? new Vec2(b.MinX, cy) : new Vec2(cx, b.MinY);
                var e = horizontal ? new Vec2(b.MaxX, cy) : new Vec2(cx, b.MaxY);
                segs.Add(new Segment { Start = s, End = e, Width = Math.Min(horizontal ? h : w, maxWidth), Bounds = b, SplitPoints = new List<Vec2> { s, e } });
            }

            // 겹치는 평행 구간 통합
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int i = 0; i < segs.Count && !merged; i++)
                    for (int j = i + 1; j < segs.Count; j++)
                    {
                        var m = MergeParallelSegments(segs[i], segs[j]);
                        if (m == null) continue;
                        segs.RemoveAt(j);
                        segs[i] = m;
                        merged = true;
                        break;
                    }
            }

            // 겹치지만 중심선이 만나지 않는 경우 연결선 추가
            int original = segs.Count;
            for (int i = 0; i < original; i++)
                for (int j = i + 1; j < original; j++)
                {
                    var l = segs[i]; var r = segs[j];
                    AddSegmentIntersections(l, r);
                    bool meet = l.SplitPoints.Any(lp => r.SplitPoints.Any(rp => Dist(lp, rp) <= NodeTolerance));
                    if (!meet && RegionsOverlap(l.Bounds, r.Bounds))
                    {
                        var cands = new[]
                        {
                            (l.Start, ClosestPointOnSegment(l.Start, r.Start, r.End)),
                            (l.End, ClosestPointOnSegment(l.End, r.Start, r.End)),
                            (ClosestPointOnSegment(r.Start, l.Start, l.End), r.Start),
                            (ClosestPointOnSegment(r.End, l.Start, l.End), r.End),
                        };
                        var best = cands[0];
                        foreach (var c in cands) if (Dist(c.Item1, c.Item2) < Dist(best.Item1, best.Item2)) best = c;
                        segs.Add(new Segment
                        {
                            Start = best.Item1, End = best.Item2, Width = Math.Min(l.Width, r.Width), Bounds = l.Bounds,
                            SplitPoints = new List<Vec2> { best.Item1, best.Item2 },
                        });
                    }
                }

            for (int i = 0; i < segs.Count; i++)
                for (int j = i + 1; j < segs.Count; j++)
                    AddSegmentIntersections(segs[i], segs[j]);

            // 그래프 (노드 / 간선)
            var nodes = new List<Vec2>();
            int NodeFor(Vec2 p)
            {
                for (int k = 0; k < nodes.Count; k++) if (Dist(nodes[k], p) <= NodeTolerance) return k;
                nodes.Add(p);
                return nodes.Count - 1;
            }
            var edges = new List<Edge>();
            var edgeKeys = new HashSet<long>();
            foreach (var s in segs)
            {
                var d = s.End - s.Start;
                double den = Vec2.Dot(d, d);
                var sorted = s.SplitPoints.OrderBy(p => Vec2.Dot(p - s.Start, d) / den).ToList();
                var split = new List<Vec2>();
                for (int k = 0; k < sorted.Count; k++)
                    if (k == 0 || Dist(sorted[k], sorted[k - 1]) > NodeTolerance) split.Add(sorted[k]);
                for (int k = 0; k + 1 < split.Count; k++)
                {
                    int a = NodeFor(split[k]), b = NodeFor(split[k + 1]);
                    if (a == b) continue;
                    long key = (long)Math.Min(a, b) * 1000003L + Math.Max(a, b);
                    if (!edgeKeys.Add(key)) continue;
                    edges.Add(new Edge { StartNode = a, EndNode = b, Width = s.Width });
                }
            }

            var adj = nodes.Select(_ => new List<int>()).ToList();
            for (int k = 0; k < edges.Count; k++) { adj[edges[k].StartNode].Add(k); adj[edges[k].EndNode].Add(k); }

            var nextEdge = new Dictionary<(int, int), int>();
            var smallJunctions = new List<int>();
            for (int node = 0; node < nodes.Count; node++)
            {
                var ei = adj[node];
                if (ei.Count == 2)
                {
                    nextEdge[(node, ei[0])] = ei[1];
                    nextEdge[(node, ei[1])] = ei[0];
                    continue;
                }
                if (ei.Count < 3) continue;
                // 분기 길이로 명확한 T자인지 판정
                int longBranches = 0;
                foreach (var first in ei)
                {
                    double len = 0; int cur = node, ce = first;
                    var visited = new HashSet<int>();
                    while (visited.Add(ce))
                    {
                        var e = edges[ce];
                        len += Dist(nodes[e.StartNode], nodes[e.EndNode]);
                        cur = e.StartNode == cur ? e.EndNode : e.StartNode;
                        if (adj[cur].Count != 2) break;
                        int prev = ce;
                        ce = adj[cur][0] != prev ? adj[cur][0] : adj[cur][1];
                    }
                    if (len >= tBranchMinLength) longBranches++;
                }
                if (longBranches < 3) smallJunctions.Add(node);
            }

            var visitedEdges = new HashSet<int>();
            var paths = new List<WorkPath>();
            void Walk(int startNode, int firstEdge)
            {
                var pn = new List<int> { startNode };
                var pe = new List<int>();
                int node = startNode;
                int? ei = firstEdge;
                while (ei.HasValue && !visitedEdges.Contains(ei.Value))
                {
                    visitedEdges.Add(ei.Value);
                    pe.Add(ei.Value);
                    var e = edges[ei.Value];
                    node = e.StartNode == node ? e.EndNode : e.StartNode;
                    pn.Add(node);
                    ei = nextEdge.TryGetValue((node, ei.Value), out var nx) ? nx : (int?)null;
                }
                if (pn.Count < 2) return;
                paths.Add(new WorkPath
                {
                    Points = pn.Select(n => nodes[n]).ToList(),
                    NodeIds = pn,
                    Width = pe.Min(k => edges[k].Width),
                    Length = pe.Sum(k => Dist(nodes[edges[k].StartNode], nodes[edges[k].EndNode])),
                });
            }
            for (int node = 0; node < nodes.Count; node++)
                foreach (var ei in adj[node])
                    if (!visitedEdges.Contains(ei) && !nextEdge.ContainsKey((node, ei))) Walk(node, ei);
            for (int k = 0; k < edges.Count; k++)
                if (!visitedEdges.Contains(k)) Walk(edges[k].StartNode, k);

            // 짧은 가지의 T자 → 한 경로로 (가장 짧은 가지를 왕복)
            foreach (int jn in smallJunctions)
            {
                var branches = paths.Select((p, i) => (p, i))
                    .Where(x => x.p.NodeIds[0] == jn || x.p.NodeIds[x.p.NodeIds.Count - 1] == jn).ToList();
                if (branches.Count != 3) continue;
                var ordered = branches.Select(x =>
                {
                    bool fwd = x.p.NodeIds[0] == jn;
                    var pts = fwd ? x.p.Points : Enumerable.Reverse(x.p.Points).ToList();
                    var ids = fwd ? x.p.NodeIds : Enumerable.Reverse(x.p.NodeIds).ToList();
                    return (pts, ids, x.p.Width, x.p.Length, x.i);
                }).OrderBy(x => x.Length).ToList();
                var rep = ordered[0]; var trav = ordered[1]; var join = ordered[2];
                var combined = new WorkPath
                {
                    Points = Enumerable.Reverse(join.pts)
                        .Concat(trav.pts.Skip(1))
                        .Concat(Enumerable.Reverse(trav.pts).Skip(1))
                        .Concat(rep.pts.Skip(1)).ToList(),
                    NodeIds = Enumerable.Reverse(join.ids)
                        .Concat(trav.ids.Skip(1))
                        .Concat(Enumerable.Reverse(trav.ids).Skip(1))
                        .Concat(rep.ids.Skip(1)).ToList(),
                    Width = ordered.Min(x => x.Width),
                    Length = join.Length + rep.Length + trav.Length * 2,
                };
                var removed = new HashSet<int>(ordered.Select(x => x.i));
                for (int k = paths.Count - 1; k >= 0; k--) if (removed.Contains(k)) paths.RemoveAt(k);
                paths.Add(combined);
            }

            return paths.Select(p => new ConveyorPath { Points = p.Points, Width = p.Width, Length = p.Length }).ToList();
        }

        static double PathLength(List<Vec2> pts)
        {
            double l = 0;
            for (int i = 1; i < pts.Count; i++) l += Dist(pts[i - 1], pts[i]);
            return l;
        }

        static Vec2? Direction(Vec2 s, Vec2 e)
        {
            double l = Dist(s, e);
            return l > GeometryTolerance ? (e - s) * (1 / l) : (Vec2?)null;
        }

        static ConveyorPath MergeParallelPaths(ConveyorPath l, ConveyorPath r)
        {
            if (l.Points.Count != 2 || r.Points.Count != 2) return null;
            var ld = Direction(l.Points[0], l.Points[1]);
            var rd = Direction(r.Points[0], r.Points[1]);
            if (ld == null || rd == null || Math.Abs(Vec2.Cross(ld.Value, rd.Value)) > ParallelSin) return null;
            double tol = Math.Max(l.Width, r.Width);
            if (l.Points.Any(a => r.Points.Any(b => Dist(a, b) <= NodeTolerance))) return null;

            var axis = ld.Value;
            var normal = new Vec2(-axis.Y, axis.X);
            var lr = l.Points.Select(p => Vec2.Dot(p, axis)).OrderBy(v => v).ToList();
            var rr = r.Points.Select(p => Vec2.Dot(p, axis)).OrderBy(v => v).ToList();
            double gap = Math.Max(0, Math.Max(lr[0], rr[0]) - Math.Min(lr[1], rr[1]));
            double lo = l.Points.Sum(p => Vec2.Dot(p, normal)) / 2;
            double ro = r.Points.Sum(p => Vec2.Dot(p, normal)) / 2;
            if (gap > tol || Math.Abs(lo - ro) > tol) return null;

            double off = (lo + ro) / 2;
            Vec2 At(double p) => axis * p + normal * off;
            var pts = new List<Vec2> { At(Math.Min(lr[0], rr[0])), At(Math.Max(lr[1], rr[1])) };
            return new ConveyorPath { Points = pts, Width = Math.Max(l.Width, r.Width), Length = PathLength(pts) };
        }

        static List<Vec2> Oriented(List<Vec2> pts, bool reverse) => reverse ? Enumerable.Reverse(pts).ToList() : new List<Vec2>(pts);

        static ConveyorPath MergeSameDirectionEndpoints(ConveyorPath l, ConveyorPath r)
        {
            if (l.Points.Count < 2 || r.Points.Count < 2) return null;
            double tol = Math.Max(l.Width, r.Width);
            foreach (bool lAtStart in new[] { true, false })
                foreach (bool rAtStart in new[] { true, false })
                {
                    var lp = Oriented(l.Points, lAtStart);
                    var rp = Oriented(r.Points, !rAtStart);
                    var lEnd = lp[lp.Count - 1]; var rStart = rp[0];
                    double gap = Dist(lEnd, rStart);
                    if (gap > tol) continue;
                    var ld = Direction(lp[lp.Count - 2], lEnd);
                    var rd = Direction(rStart, rp[1]);
                    if (ld == null || rd == null || Vec2.Dot(ld.Value, rd.Value) <= 0 ||
                        Math.Abs(Vec2.Cross(ld.Value, rd.Value)) > ParallelSin) continue;
                    var join = (lEnd + rStart) * 0.5;
                    var pts = lp.Take(lp.Count - 1).ToList();
                    if (gap > GeometryTolerance) pts.Add(join);
                    pts.AddRange(rp.Skip(1));
                    return new ConveyorPath { Points = pts, Width = Math.Max(l.Width, r.Width), Length = PathLength(pts) };
                }
            return null;
        }

        static Vec2? LineIntersection(Vec2 ls, Vec2 le, Vec2 rs, Vec2 re)
        {
            var ld = le - ls; var rd = re - rs;
            double den = Vec2.Cross(ld, rd);
            if (Math.Abs(den) <= GeometryTolerance) return null;
            return ls + ld * (Vec2.Cross(rs - ls, rd) / den);
        }

        static ConveyorPath MergeCornerConnected(ConveyorPath l, ConveyorPath r)
        {
            if (l.Points.Count < 2 || r.Points.Count < 2) return null;
            double tol = Math.Max(l.Width, r.Width) * 1.5;
            foreach (bool lAtStart in new[] { true, false })
                foreach (bool rAtStart in new[] { true, false })
                {
                    var lPoint = lAtStart ? l.Points[0] : l.Points[l.Points.Count - 1];
                    var rPoint = rAtStart ? r.Points[0] : r.Points[r.Points.Count - 1];
                    double gap = Dist(lPoint, rPoint);
                    if (gap <= NodeTolerance || gap > tol) continue;
                    var lp = Oriented(l.Points, lAtStart);
                    var rp = Oriented(r.Points, !rAtStart);
                    var lPrev = lp[lp.Count - 2]; var lLast = lp[lp.Count - 1];
                    var rNext = rp[1];
                    var ld = Direction(lPrev, lLast);
                    var rd = Direction(rp[0], rNext);
                    if (ld == null || rd == null || Math.Abs(Vec2.Cross(ld.Value, rd.Value)) <= ParallelSin) continue;
                    var x = LineIntersection(lPrev, lLast, rp[0], rNext);
                    var join = x.HasValue && Dist(x.Value, lLast) <= tol && Dist(x.Value, rp[0]) <= tol
                        ? x.Value : (lLast + rp[0]) * 0.5;
                    var pts = lp.Take(lp.Count - 1).ToList();
                    pts.Add(join);
                    pts.AddRange(rp.Skip(1));
                    return new ConveyorPath { Points = pts, Width = Math.Max(l.Width, r.Width), Length = PathLength(pts) };
                }
            return null;
        }

        /// <summary>가까운 경로 통합 (평행 / 같은 방향 끝점 / 코너)</summary>
        public static List<ConveyorPath> MergeNearby(List<ConveyorPath> input)
        {
            var paths = new List<ConveyorPath>(input);
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int i = 0; i < paths.Count && !merged; i++)
                    for (int j = i + 1; j < paths.Count; j++)
                    {
                        var m = MergeParallelPaths(paths[i], paths[j])
                                ?? MergeSameDirectionEndpoints(paths[i], paths[j])
                                ?? MergeCornerConnected(paths[i], paths[j]);
                        if (m == null) continue;
                        paths.RemoveAt(j);
                        paths[i] = m;
                        merged = true;
                        break;
                    }
            }
            return paths;
        }

        /// <summary>짧은 경로 제외 (기본 1m 이하)</summary>
        public static List<ConveyorPath> FilterShort(List<ConveyorPath> paths, double minLength = 1) =>
            paths.Where(p => p.Length > minLength).ToList();
    }
}
