using System;
using System.Collections.Generic;

// Dot Map Maker - original top-down oblique pixel background generator: autumn forest, lakes, river, bridge, village, manor, central stone plaza.
// 640x360 native, layout leaves the board plaza (centre-top) clear. Everything is procedural (no external art).
// The core touches no image library: reading and writing pictures goes through `Images`, so the same file runs in
// Windows PowerShell (System.Drawing, tools/DotMapImagesDrawing.cs) and in Unity (Texture2D, the Unity package).
public static class DotMapMaker
{
    // ---------- image I/O (set by the host before Build) ----------
    // Pixels are ARGB ints, row-major, top row first.
    public interface IImages
    {
        int[] Load(string path, out int w, out int h);
        void Save(string path, int w, int h, int[] argb);   // creates the folder if needed
        void SaveText(string path, string text);              // creates the folder if needed
    }
    public static IImages Images;
    static IImages Img { get { if (Images == null) throw new InvalidOperationException("DotMapMaker.Images is not set (System.Drawing or Unity adapter)"); return Images; } }

    static int W = 880, H = 900; // world canvas (2x native). The original 640x360 layout ("core") sits at OX,OY so phones in landscape AND portrait are covered
    // Canvas size in world px (even numbers, at least the 640x360 core). The core stays centred: OX = (MapW-640)/2,
    // OY = (MapH-360)/2, so 880x900 keeps the original OX=120, OY=270 and the default maps exactly as they were.
    public static int MapW = 880, MapH = 900;
    public static int OX = 120, OY = 270; // core (0,0) in world px; board centre (320,140) core = (440,410) world at the default size
    static bool downsampled;   // after Downsample: arrays are native resolution, objects are being drawn
    static int[] px = new int[W * H];
    static byte[] kind = new byte[W * H];          // 0 land, 1 water, 2 plaza, 3 path, 4 clearing
    static float[] wdist = new float[W * H];       // distance to water (land) in px, capped
    static Random rnd;

    // ---------- portable math ----------
    // Math.Sin/Cos/Atan2/Exp/Pow come from each runtime's own C library and can differ in the last bit between Windows
    // PowerShell (.NET Framework) and Unity (Mono). Where such a value decides a pixel (an (int) cast, a threshold), one
    // runtime can tip the other way (seen at 1760x1800: one house faced 0 in one host and 45 in the other). These use only
    // + - * / Floor Round Sqrt and bit tricks, which IEEE fixes exactly, so both hosts get the same bits.
    const double PIO2_HI = 1.5707963267341256, PIO2_LO = 6.077100506506192e-11;   // pi/2 split (fdlibm pio2_1, pio2_1t)
    static double SinPoly(double r) { double z = r * r; return r + r * z * (-1.0 / 6 + z * (1.0 / 120 + z * (-1.0 / 5040 + z * (1.0 / 362880 + z * (-1.0 / 39916800 + z * (1.0 / 6227020800 + z * (-1.0 / 1307674368000))))))); }
    static double CosPoly(double r) { double z = r * r; return 1 + z * (-0.5 + z * (1.0 / 24 + z * (-1.0 / 720 + z * (1.0 / 40320 + z * (-1.0 / 3628800 + z * (1.0 / 479001600 + z * (-1.0 / 87178291200))))))); }
    static double Reduce(double x, out int q)
    {
        double k = NetRound(x / 1.5707963267948966);
        q = (int)((long)k & 3);
        return (x - k * PIO2_HI) - k * PIO2_LO;
    }
    public static double DSin(double x) { int q; double r = Reduce(x, out q); return q == 0 ? SinPoly(r) : q == 1 ? CosPoly(r) : q == 2 ? -SinPoly(r) : -CosPoly(r); }
    public static double DCos(double x) { int q; double r = Reduce(x, out q); return q == 0 ? CosPoly(r) : q == 1 ? -SinPoly(r) : q == 2 ? -CosPoly(r) : SinPoly(r); }
    static double AtanSmall(double z)   // |z| <= 1: halve the angle twice (|z| <= tan(pi/16)), then the series
    {
        z = z / (1 + Math.Sqrt(1 + z * z)); z = z / (1 + Math.Sqrt(1 + z * z));
        double z2 = z * z, term = z, sum = z;
        for (int n = 1; n <= 14; n++) { term *= -z2; sum += term / (2 * n + 1); }
        return 4 * sum;
    }
    public static double DAtan2(double y, double x)
    {
        if (x == 0 && y == 0) return 0;
        double ax = Math.Abs(x), ay = Math.Abs(y);
        double a = ay <= ax ? AtanSmall(ay / ax) : 1.5707963267948966 - AtanSmall(ax / ay);
        if (x < 0) a = 3.141592653589793 - a;
        return y < 0 ? -a : a;
    }
    public static double DExp(double x)
    {
        if (x < -700) return 0; if (x > 700) x = 700;
        double n = NetRound(x / 0.6931471805599453);
        double r = (x - n * 0.6931471803691238) - n * 1.9082149292705877e-10;
        double term = 1, sum = 1;
        for (int k = 1; k <= 16; k++) { term *= r / k; sum += term; }
        return sum * BitConverter.Int64BitsToDouble((long)((int)n + 1023) << 52);
    }
    public static double DLog(double x)
    {
        if (x <= 0) return double.NegativeInfinity;
        long bits = BitConverter.DoubleToInt64Bits(x); int e = (int)((bits >> 52) & 0x7FF) - 1023;
        double m = BitConverter.Int64BitsToDouble((bits & 0x000FFFFFFFFFFFFFL) | 0x3FF0000000000000L);
        if (m > 1.4142135623730951) { m *= 0.5; e++; }
        double f = (m - 1) / (m + 1), f2 = f * f, term = f, sum = f;
        for (int k = 1; k <= 16; k++) { term *= f2; sum += term / (2 * k + 1); }
        return 2 * sum + e * 0.6931471803691238 + e * 1.9082149292705877e-10;
    }
    public static double DPow(double a, double b) { return a <= 0 ? 0 : DExp(b * DLog(a)); }

    // .NET Framework's own Math.Round, step by step (COMDouble::Round): x + 0.5, floor, and a tie goes to the even side,
    // where "tie" means x + 0.5 lands exactly on a whole number after rounding. So 0.5000000000000001 counts as a tie and
    // goes to 0, while Mono rounds it to 1. The PowerShell build always used this, so keeping it keeps every map as it was.
    public static double NetRound(double x)
    {
        if (x == (double)(long)x) return x;
        double t = x + 0.5, f = Math.Floor(t);
        if (f == t && (t % 2.0) != 0) f -= 1.0;
        return x < 0 ? -Math.Abs(f) : Math.Abs(f);
    }

    // ---------- portable sort ----------
    // List.Sort is unstable and the order of equal keys differs between hosts: Windows PowerShell 5.1 runs .NET Framework's
    // legacy depth-limited quicksort, Unity's Mono runs introsort. Objects are drawn in y order with many equal y, so that
    // order shows in the picture. This is the legacy quicksort (ArraySortHelper.DepthLimitedQuickSort, depth 32) copied
    // step by step: every host draws exactly the map the PowerShell build always drew.
    static void SortNetFx<T>(List<T> list, Comparison<T> cmp)
    {
        int n = list.Count; if (n < 2) return;
        var a = list.ToArray();
        QuickSort(a, 0, n - 1, cmp, 32);
        for (int i = 0; i < n; i++) list[i] = a[i];
    }
    static void QuickSort<T>(T[] k, int left, int right, Comparison<T> cmp, int depth)
    {
        do
        {
            if (depth == 0) { HeapSort(k, left, right, cmp); return; }
            int i = left, j = right, mid = i + ((j - i) >> 1);
            SwapIfGreater(k, cmp, i, mid); SwapIfGreater(k, cmp, i, j); SwapIfGreater(k, cmp, mid, j);
            T x = k[mid];
            do
            {
                while (cmp(k[i], x) < 0) i++;
                while (cmp(x, k[j]) < 0) j--;
                if (i > j) break;
                if (i < j) { T t = k[i]; k[i] = k[j]; k[j] = t; }
                i++; j--;
            } while (i <= j);
            depth--;
            if (j - left <= right - i) { if (left < j) QuickSort(k, left, j, cmp, depth); left = i; }
            else { if (i < right) QuickSort(k, i, right, cmp, depth); right = j; }
        } while (left < right);
    }
    static void SwapIfGreater<T>(T[] k, Comparison<T> cmp, int a, int b) { if (a != b && cmp(k[a], k[b]) > 0) { T t = k[a]; k[a] = k[b]; k[b] = t; } }
    static void Swap<T>(T[] k, int i, int j) { if (i != j) { T t = k[i]; k[i] = k[j]; k[j] = t; } }
    static void HeapSort<T>(T[] k, int lo, int hi, Comparison<T> cmp)
    {
        int n = hi - lo + 1;
        for (int i = n >> 1; i >= 1; i--) DownHeap(k, i, n, lo, cmp);
        for (int i = n; i > 1; i--) { Swap(k, lo, lo + i - 1); DownHeap(k, 1, i - 1, lo, cmp); }
    }
    static void DownHeap<T>(T[] k, int i, int n, int lo, Comparison<T> cmp)
    {
        T d = k[lo + i - 1];
        while (i <= n >> 1)
        {
            int child = 2 * i;
            if (child < n && cmp(k[lo + child - 1], k[lo + child]) < 0) child++;
            if (!(cmp(d, k[lo + child - 1]) < 0)) break;
            k[lo + i - 1] = k[lo + child - 1]; i = child;
        }
        k[lo + i - 1] = d;
    }

    static int C(string hex) { return Convert.ToInt32(hex.TrimStart('#'), 16) | unchecked((int)0xFF000000); }
    static int R(int c) { return (c >> 16) & 255; } static int G(int c) { return (c >> 8) & 255; } static int B(int c) { return c & 255; }
    static int Mix(int a, int b, double t) { return unchecked((int)0xFF000000) | ((int)(R(a) + (R(b) - R(a)) * t) << 16) | ((int)(G(a) + (G(b) - G(a)) * t) << 8) | (int)(B(a) + (B(b) - B(a)) * t); }
    static int Mul(int a, double k) { return Mix(unchecked((int)0xFF000000), a, k); }

    // ---------- noise ----------
    public static int NoiseSalt = 0; // changes every noise field per seed (0 keeps the original look)
    static double Hash(int x, int y, int s) { unchecked { uint h = (uint)(x * 374761393 + y * 668265263 + (s + NoiseSalt) * 982451653); h = (h ^ (h >> 13)) * 1274126177u; h ^= h >> 16; return (h & 0xFFFFFF) / (double)0x1000000; } }
    static double Smooth(double t) { return t * t * (3 - 2 * t); }
    static double VNoise(double x, double y, int s)
    {
        int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y); double fx = Smooth(x - xi), fy = Smooth(y - yi);
        double a = Hash(xi, yi, s), b = Hash(xi + 1, yi, s), c = Hash(xi, yi + 1, s), d = Hash(xi + 1, yi + 1, s);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }
    static double Fbm(double x, double y, int s, int oct)
    {
        double v = 0, amp = 0.5, f = 1, n = 0;
        for (int i = 0; i < oct; i++) { v += VNoise(x * f, y * f, s + i * 17) * amp; n += amp; amp *= 0.5; f *= 2; }
        return v / n;
    }
    static readonly int[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
    static double Dither(int x, int y) { return (Bayer[(y & 3) * 4 + (x & 3)] + 0.5) / 16.0; }

    // ---------- palette ----------
    static readonly int[] Water = { C("#2f3a4b"), C("#3a4659"), C("#465469"), C("#566479"), C("#6b788c"), C("#8590a2") };
    static readonly int Mud = C("#4a463b"), Bank = C("#5c5745"), Sand = C("#8b8268"), Sand2 = C("#9d937a");
    static readonly int[] Ground = { C("#5f5d4a"), C("#6c6a54"), C("#7a775f"), C("#878369") };
    static readonly int[] Grass = { C("#46523d"), C("#525e45"), C("#5f6a4d") };
    static readonly int[] PathC = { C("#7f7a64"), C("#948d74"), C("#a39b82") };
    static readonly int[] Stone = { C("#5d5f63"), C("#74777b"), C("#8c8f92"), C("#a5a7a8") };
    static int[][] Trees = {
        new[]{ C("#1f2e29"), C("#2b3e34"), C("#385140"), C("#48654d"), C("#5c7a59") }, // pine green
        new[]{ C("#25352b"), C("#334733"), C("#425c3d"), C("#557249"), C("#6c8a55") }, // leafy green
        new[]{ C("#4a2a1c"), C("#6e3a20"), C("#94522a"), C("#b86e34"), C("#d49045") }, // orange
        new[]{ C("#5e4413"), C("#83621b"), C("#a98224"), C("#c9a132"), C("#e2c35a") }, // yellow
        new[]{ C("#3b2a22"), C("#523829"), C("#6b4a32"), C("#86603f"), C("#9e7a52") }, // brown
    };
    static readonly int[] Roof = { C("#4f2d1c"), C("#6e3d22"), C("#8d522c"), C("#a8693a"), C("#c2844c") };
    static readonly int[] Wall = { C("#5f6267"), C("#8b8f94"), C("#b3b6b8"), C("#d5d6d4") };

    // ---------- shapes ----------
    struct Blob { public double x, y, rx, ry; public Blob(double a, double b, double c, double d) { x = a; y = b; rx = c; ry = d; } }
    static List<Blob> lakes = new List<Blob>();
    static List<double[]> river = new List<double[]>(); static List<double[]> river2 = new List<double[]>();   // polyline x,y,width
    static List<double[]> paths = new List<double[]>();   // segments x0,y0,x1,y1,w
    static List<double[]> bridges = new List<double[]>(); // x0,y0,x1,y1,w

    static double SegDist(double px0, double py0, double ax, double ay, double bx, double by, out double t)
    {
        double vx = bx - ax, vy = by - ay, l = vx * vx + vy * vy;
        t = l > 0 ? Math.Max(0, Math.Min(1, ((px0 - ax) * vx + (py0 - ay) * vy) / l)) : 0;
        double dx = px0 - (ax + vx * t), dy = py0 - (ay + vy * t); return Math.Sqrt(dx * dx + dy * dy);
    }

    static bool IsWaterShape(int x, int y)
    {
        double n = Fbm(x * 0.035, y * 0.035, 11, 4) - 0.5;
        foreach (var b in lakes)
        {
            double dx = (x - b.x) / b.rx, dy = (y - b.y) / b.ry;
            if (dx * dx + dy * dy < 1 + n * 0.55) return true;
        }
        for (int i = 0; i + 1 < river.Count; i++)
        {
            double t; double d = SegDist(x, y, river[i][0], river[i][1], river[i + 1][0], river[i + 1][1], out t);
            double w = river[i][2] + (river[i + 1][2] - river[i][2]) * t;
            if (d < w * 0.5 * (1 + n * 0.5)) return true;
        }
        for (int i = 0; i + 1 < river2.Count; i++)
        {
            double t; double d = SegDist(x, y, river2[i][0], river2[i][1], river2[i + 1][0], river2[i + 1][1], out t);
            double w = river2[i][2] + (river2[i + 1][2] - river2[i][2]) * t;
            if (d < w * 0.5 * (1 + n * 0.5)) return true;
        }
        return false;
    }

    // ---------- random layout (per seed): lakes, a river, villages, a manor, paths and bridges ----------
    public static bool RandomLayout = false;
    public static string VillageSize = "medium"; // per village: small / medium / large / xlarge / xxlarge / mixed, or a list "xxlarge,small,small" (random layout only)
    static List<object[]> genB = new List<object[]>(); // name, angle, x, y (core coords)
    static int manorX = 85, manorY = 84;               // manor court centre (core coords)
    static bool WaterAt0(double x, double y) { return IsWaterShape((int)x, (int)y); }

    // ---------- roads and water (random layout) ----------
    public static double MaxBridge = 140;   // longest water crossing a bridge may span (core px); wider water is avoided
    // Water runs along one road segment (core coords): { u0, u1, length, crossing (1: water on both sides at most of the
    // run), touches the segment start (1/0), touches the segment end (1/0) }.
    static List<double[]> WaterRuns(double[] g)
    {
        var runs = new List<double[]>();
        double len = Math.Sqrt((g[2] - g[0]) * (g[2] - g[0]) + (g[3] - g[1]) * (g[3] - g[1])); if (len < 1e-6) return runs;
        double dx0 = (g[2] - g[0]) / len, dy0 = (g[3] - g[1]) / len;
        int steps = (int)(len / 2) + 1, rs = -1;
        for (int s = 0; s <= steps; s++)
        {
            double u = s / (double)steps; bool w = WaterAt0(g[0] + (g[2] - g[0]) * u, g[1] + (g[3] - g[1]) * u);
            if (w && rs < 0) rs = s;
            if ((!w || s == steps) && rs >= 0)
            {
                double runLen = (s - rs) * len / steps;
                // a real crossing has water on BOTH sides of the road along the run (checked at a quarter, half, three quarters)
                int hits = 0;
                for (int q = 1; q <= 3; q++)
                {
                    double um = (rs + (s - rs) * q / 4.0) / steps, cx = g[0] + (g[2] - g[0]) * um, cy = g[1] + (g[3] - g[1]) * um;
                    if (WaterAt0(cx - dy0 * 12, cy + dx0 * 12) && WaterAt0(cx + dy0 * 12, cy - dx0 * 12)) hits++;
                }
                runs.Add(new[]{ rs / (double)steps, s / (double)steps, runLen, hits >= 2 ? 1.0 : 0.0, rs == 0 ? 1.0 : 0.0, (w && s == steps) ? 1.0 : 0.0 });
                rs = -1;
            }
        }
        return runs;
    }
    // price of a two-segment road: its length plus what its water costs
    static double RoadCost(double[][] seg)
    {
        double cost = 0;
        for (int i = 0; i < seg.Length; i++)
        {
            var g = seg[i]; cost += Math.Sqrt((g[2] - g[0]) * (g[2] - g[0]) + (g[3] - g[1]) * (g[3] - g[1]));
            foreach (var run in WaterRuns(g))
            {
                bool atBend = BendWet(seg, i, run);
                // a bridge can't bend: costlier than any straight road, even one over too wide water (it used to cost
                // 3000, less than a long straight crossing, so a bent bridge won and split a too-long crossing in two)
                if (atBend) cost += 100000;
                if (run[3] > 0.5) cost += run[2] <= 80 ? 40 + run[2] * 2 : run[2] <= MaxBridge ? 800 + run[2] * 6 : 20000 + run[2] * 10;
                else cost += 600 + run[2] * 40;                                             // road in the water along a shore
            }
        }
        return cost;
    }
    // Water at the road's bend: a run touching it, or a crossing that ends within 10 px of it (its bridge reaches 8 px
    // past the shore, so the bridges of both legs would meet at the bend and make one bent bridge).
    static bool BendWet(double[][] seg, int i, double[] run)
    {
        var g = seg[i]; double len = Math.Sqrt((g[2] - g[0]) * (g[2] - g[0]) + (g[3] - g[1]) * (g[3] - g[1]));
        double near = len > 0 ? 10 / len : 1;
        if (i == 0) return run[5] > 0.5 || (run[3] > 0.5 && run[1] >= 1 - near);
        return run[4] > 0.5 || (run[3] > 0.5 && run[0] <= near);
    }
    static bool ManorSpotDry(int mx, int my)
    {
        for (int dy = -24; dy <= 24; dy += 8) for (int dx = -34; dx <= 34; dx += 8) if (WaterAt0(mx + dx, my + dy) || PlazaD(mx + dx, my + dy) < 1.05) return false;
        return true;
    }
    static bool HopelessRoad(double[][] seg)
    {
        for (int i = 0; i < seg.Length; i++)
            foreach (var run in WaterRuns(seg[i]))
            {
                if (run[3] > 0.5 && run[2] > MaxBridge) return true;
                if (BendWet(seg, i, run)) return true;   // its bend stands in the water
            }
        return false;
    }
    static void GenLayout(Random r)
    {
        lakes.Clear(); river.Clear(); river2.Clear(); paths.Clear(); bridges.Clear(); genB.Clear();
        // the canvas in core coordinates, and how much bigger than the default it is: lakes and villages scale with the area
        // (at the default size every number below is exactly the original one, so old seeds don't change)
        int cx0 = -OX, cx1 = MapW - OX, cy0 = -OY, cy1 = MapH - OY;
        double area = (MapW * (double)MapH) / (880.0 * 900.0);
        // lakes: keep clear of the board plaza
        int nl = 5 + r.Next(4);
        if (area != 1) nl = Math.Max(1, (int)NetRound(nl * area));
        int lakeTries = (int)(400 * Math.Max(1, area));
        for (int tries = 0; tries < lakeTries && lakes.Count < nl; tries++)
        {
            double cx = (cx0 - 20) + r.NextDouble() * (cx1 - cx0 + 40), cy = (cy0 - 20) + r.NextDouble() * (cy1 - cy0 + 40), rx = 60 + r.NextDouble() * 150, ry = 40 + r.NextDouble() * 70;
            bool ok = true;
            for (int k = 0; k < 24 && ok; k++) { double a = k * Math.PI / 12; if (PlazaD((int)(cx + DCos(a) * rx * 1.3), (int)(cy + DSin(a) * ry * 1.3)) < 1.35) ok = false; }
            if (PlazaD((int)cx, (int)cy) < 1.6) ok = false;
            if (ok) lakes.Add(new Blob(cx, cy, rx, ry));
        }
        // a river between two lakes, bending, kept off the plaza
        if (lakes.Count >= 2 && r.NextDouble() < 0.85)
        {
            for (int tries = 0; tries < 60; tries++)
            {
                var A = lakes[r.Next(lakes.Count)]; var Bk = lakes[r.Next(lakes.Count)]; if (A.x == Bk.x) continue;
                var pts = new List<double[]>(); double w0 = 20 + r.NextDouble() * 10;
                for (int k = 0; k <= 5; k++)
                {
                    double t = k / 5.0, x = A.x + (Bk.x - A.x) * t, y = A.y + (Bk.y - A.y) * t;
                    double nx = -(Bk.y - A.y), ny = Bk.x - A.x, nl2 = Math.Sqrt(nx * nx + ny * ny) + 1e-6; nx /= nl2; ny /= nl2;
                    double j = (k == 0 || k == 5) ? 0 : (r.NextDouble() - 0.5) * 120; pts.Add(new[]{ x + nx * j, y + ny * j, w0 + (r.NextDouble() - 0.5) * 6 });
                }
                bool ok = true;
                for (int k = 0; k + 1 < pts.Count && ok; k++) for (int s = 0; s <= 10; s++) { double t = s / 10.0; if (PlazaD((int)(pts[k][0] + (pts[k + 1][0] - pts[k][0]) * t), (int)(pts[k][1] + (pts[k + 1][1] - pts[k][1]) * t)) < 1.3) ok = false; }
                if (ok) { river.AddRange(pts); break; }
            }
        }
        // manor: on one side of the plaza, on land
        bool manorFound = false;
        for (int tries = 0; tries < 200; tries++)
        {
            double a = r.NextDouble() < 0.5 ? Math.PI + (r.NextDouble() - 0.5) * 1.2 : (r.NextDouble() - 0.5) * 1.2; double d = Plaza ? 1.55 + r.NextDouble() * 0.3 : r.NextDouble() * 0.9; // no plaza: the manor can take the middle
            int mx = (int)(320 + DCos(a) * 212 * d), my = (int)(140 + DSin(a) * 100 * d);
            if (ManorSpotDry(mx, my)) { manorX = mx; manorY = my; manorFound = true; break; }
        }
        // none of those was dry (lakes crowd the middle, mostly on big maps without the plaza): the manor used to stay at
        // its old spot, even in a lake. Search outward from the middle, ring by ring, for the first dry spot on the canvas.
        for (int ring = 1; ring <= 60 && !manorFound; ring++)
            for (int s = 0; s < 8 * ring && !manorFound; s++)
            {
                double a = s * 2 * Math.PI / (8 * ring), d = ring * 0.1;
                int mx = (int)(320 + DCos(a) * 212 * d), my = (int)(140 + DSin(a) * 100 * d);
                if (mx - 40 < cx0 || mx + 40 > cx1 || my - 30 < cy0 || my + 30 > cy1) continue;
                if (ManorSpotDry(mx, my)) { manorX = mx; manorY = my; manorFound = true; }
            }
        // villages: near water, away from the plaza, the manor and each other
        // each village (building clump) has its own size: 0 small, 1 medium, 2 large, 3 xlarge, 4 xxlarge. Per size: houses, spread,
        // tries, and a half-gap; two villages keep apart by the sum of their half-gaps (medium+medium = the original 150x110).
        int[] hMin = { 3, 6, 12, 20, 30 }, hRange = { 3, 6, 8, 10, 15 }, hTries = { 120, 120, 400, 700, 1200 }, halfGX = { 60, 75, 105, 140, 175 }, halfGY = { 45, 55, 75, 95, 120 };
        double[] spX = { 60, 90, 140, 200, 260 }, spY = { 40, 60, 90, 120, 160 };
        string[] sizeNames = { "small", "medium", "large", "xlarge", "xxlarge" };
        string[] vsl = VillageSize.ToLower().Split(','); for (int k = 0; k < vsl.Length; k++) vsl[k] = vsl[k].Trim();
        var vc = new List<int[]>(); int nv = 3 + r.Next(2);
        if (area != 1) nv = Math.Max(1, (int)NetRound(nv * area));   // a bigger canvas holds more villages
        if (vsl.Length > 1) nv = vsl.Length;   // a list names every village in turn
        var vsz = new int[nv];
        for (int k = 0; k < nv; k++)
        {
            string s = vsl.Length > 1 ? vsl[k] : vsl[0];
            int si = Array.IndexOf(sizeNames, s);
            if (si < 0 && s != "mixed") throw new ArgumentException("VillageSize: unknown size '" + s + "' (small, medium, large, xlarge, xxlarge, mixed)");
            vsz[k] = si >= 0 ? si : r.Next(4);   // mixed: small..xlarge. "medium" draws nothing (keeps old seeds)
        }
        // Rule for every check below: a medium village keeps the original behaviour and RNG calls, so old seeds don't change.
        // Big villages go first; a village that finds no room within its share of tries steps down one size when a smaller
        // village is waiting behind it, so one oversized village can't block the rest of a list.
        Array.Sort(vsz); Array.Reverse(vsz);
        int slot = 0, slotTries = 0;
        int villageTries = (int)(800 * Math.Max(1, area));
        for (int tries = 0; tries < villageTries && slot < nv; tries++)
        {
            if (++slotTries > villageTries / nv && slot + 1 < nv && vsz[slot + 1] < vsz[slot]) { vsz[slot]--; slotTries = 0; }
            int x = (cx0 + 20) + r.Next(cx1 - cx0 - 40), y = (cy0 + 20) + r.Next(cy1 - cy0 - 40);
            if (WaterAt0(x, y) || PlazaD(x, y) < 1.7) continue;
            bool nearW = false; for (int k = 0; k < 12 && !nearW; k++) { double a = k * Math.PI / 6; if (WaterAt0(x + DCos(a) * 45, y + DSin(a) * 30)) nearW = true; }
            if (!nearW) continue;
            int sz = vsz[slot];
            // keep most of the spread on the canvas (core -120..760 x -270..630)
            if (sz != 1 && (x < cx0 + spX[sz] * 0.3 || x > cx1 - spX[sz] * 0.3 || y < cy0 + spY[sz] * 0.3 || y > cy1 - spY[sz] * 0.3)) continue;
            // stay clear of the manor court and its three outbuildings: the spread must not reach it
            int mgX = sz == 1 ? 120 : Math.Max(120, (int)(spX[sz] / 2) + 50), mgY = sz == 1 ? 90 : Math.Max(90, (int)(spY[sz] / 2) + 70);
            bool far = Math.Abs(x - manorX) > mgX || Math.Abs(y - manorY) > mgY; foreach (var v in vc) if (Math.Abs(v[0] - x) < halfGX[sz] + halfGX[v[2]] && Math.Abs(v[1] - y) < halfGY[sz] + halfGY[v[2]]) far = false;
            if (!far) continue;
            vc.Add(new[]{ x, y, sz }); slot++; slotTries = 0;
        }
        var genBsz = new List<int>();   // village size of each genB house (for clearing the road through big villages)
        var genBv = new List<int[]>();  // village (x, y, size) of each genB house (for facing)
        string[] names = { "buildings/cottage_front", "buildings/cottage_angled", "buildings/cottage_front", "buildings/warehouse", "buildings/cottage_front", "buildings/sawmill_repaired", "buildings/coastal_outbuilding" };
        foreach (var v in vc)
        {
            int sz = v[2], n = hMin[sz] + r.Next(hRange[sz]), placed = 0;
            for (int tries = 0; tries < hTries[sz] && placed < n; tries++)
            {
                int x = v[0] + (int)((r.NextDouble() - 0.5) * spX[sz]), y = v[1] + (int)((r.NextDouble() - 0.5) * spY[sz]);
                if (WaterAt0(x, y) || WaterAt0(x - 7, y) || WaterAt0(x + 7, y) || WaterAt0(x, y - 12) || PlazaD(x, y) < 1.3) continue;
                // a house fully on the canvas (anchor = bottom centre, about x±13, y-16..y+5) and off the manor grounds
                if (sz != 1 && (x < cx0 + 13 || x > cx1 - 13 || y < cy0 + 16 || y > cy1 - 5 || (Math.Abs(x - manorX) < 50 && y > manorY - 40 && y < manorY + 70))) continue;
                bool clash = false; foreach (var b in genB) if (Math.Abs((int)b[2] - x) < 17 && Math.Abs((int)b[3] - y) < 13) clash = true;
                if (clash) continue;
                string nm = names[r.Next(names.Length)]; int ang = nm.Contains("angled") ? (r.NextDouble() < 0.5 ? 45 : 315) : 0;
                genB.Add(new object[]{ nm, ang, x, y }); genBsz.Add(sz); genBv.Add(v); placed++;
            }
        }
        // paths: plaza edge -> manor and each village, one bend; bridges where a path crosses a narrow water run
        // Road network as a tree: each place connects to the NEAREST already-connected point (plaza ring or manor gate,
        // or a village already on the network), so two roads never run side by side toward the same area.
        var targets = new List<int[]>(); if (Plaza) targets.Add(new[]{ manorX, manorY + 26 }); targets.AddRange(vc);
        var nodes = new List<double[]>(); if (!Plaza) nodes.Add(new double[]{ manorX, manorY + 26 });
        var todo = new List<int[]>(targets);
        while (todo.Count > 0)
        {
            // pick the place closest to the network
            int bi = 0; double bd = 1e18, bsx = 0, bsy = 0;
            for (int q = 0; q < todo.Count; q++)
            {
                var t0 = todo[q];
                if (Plaza)
                {
                    double ang0 = DAtan2((t0[1] - 140) / 100.0, (t0[0] - 320) / 212.0);
                    double px0 = 320 + DCos(ang0) * 212 * 0.92, py0 = 140 + DSin(ang0) * 100 * 0.92, dd0 = (px0 - t0[0]) * (px0 - t0[0]) + (py0 - t0[1]) * (py0 - t0[1]);
                    if (dd0 < bd) { bd = dd0; bi = q; bsx = px0; bsy = py0; }
                }
                foreach (var nd in nodes) { double dd = (nd[0] - t0[0]) * (nd[0] - t0[0]) + (nd[1] - t0[1]) * (nd[1] - t0[1]); if (dd < bd) { bd = dd; bi = q; bsx = nd[0]; bsy = nd[1]; } }
            }
            var t = todo[bi]; todo.RemoveAt(bi);
            // a village centre can lie in its cove's water: the road (and later roads from here) ends on the nearest dry
            // ground instead of a bridge running out to the centre
            if (WaterAt0(t[0], t[1]))
            {
                bool moved = false;
                for (int rr = 2; rr <= 40 && !moved; rr += 2)
                    for (int s = 0; s < 4 * rr && !moved; s++)
                    {
                        double a = s * 2 * Math.PI / (4 * rr);
                        int qx = t[0] + (int)NetRound(DCos(a) * rr), qy = t[1] + (int)NetRound(DSin(a) * rr);
                        if (!WaterAt0(qx, qy) && !WaterAt0(qx + 3, qy) && !WaterAt0(qx - 3, qy) && !WaterAt0(qx, qy + 3) && !WaterAt0(qx, qy - 3)) { t = new[]{ qx, qy }; moved = true; }
                    }
            }
            // The road may start from any point already on the network (nearest three) and bends once. Several bends are
            // tried; the cheapest road wins: short, little water, every water crossing a clean bridge (water on both sides,
            // not over the bend, not too long). A road that only grazes a shore or runs into a wide lake costs a lot.
            var starts = new List<double[]>();
            if (Plaza)
            {
                double ang0 = DAtan2((t[1] - 140) / 100.0, (t[0] - 320) / 212.0);
                double px0 = 320 + DCos(ang0) * 212 * 0.92, py0 = 140 + DSin(ang0) * 100 * 0.92;
                starts.Add(new[]{ px0, py0, (px0 - t[0]) * (px0 - t[0]) + (py0 - t[1]) * (py0 - t[1]) });
            }
            foreach (var nd in nodes) starts.Add(new[]{ nd[0], nd[1], (nd[0] - t[0]) * (nd[0] - t[0]) + (nd[1] - t[1]) * (nd[1] - t[1]) });
            SortNetFx(starts, (a, b) => a[2].CompareTo(b[2]));
            double bestCost = 1e18; double[][] best = null;
            for (int si = 0; si < Math.Min(3, starts.Count); si++)
                for (int k = 0; k < 10; k++)
                {
                    double sx = starts[si][0], sy = starts[si][1];
                    double spreadX = k < 5 ? 50 : 140, spreadY = k < 5 ? 40 : 100;
                    double ox = k == 0 ? 0 : (r.NextDouble() - 0.5) * spreadX, oy = k == 0 ? 0 : (r.NextDouble() - 0.5) * spreadY;
                    double mx = (sx + t[0]) / 2 + ox, my = (sy + t[1]) / 2 + oy;
                    double[][] cand = { new[]{ sx, sy, mx, my }, new[]{ mx, my, t[0], t[1] } };
                    double c = RoadCost(cand) + si * 15;   // slight preference for the nearest start
                    if (c < bestCost) { bestCost = c; best = cand; }
                }
            // nothing clean among those: look wider (every start, bends anywhere around the way) with its own random
            // stream, so maps that never get here keep exactly their roads
            if (best != null && HopelessRoad(best))
            {
                var r2 = new Random(t[0] * 7919 + t[1] * 104729 + todo.Count);
                for (int si = 0; si < starts.Count; si++)
                    for (int k = 0; k < 40; k++)
                    {
                        double sx = starts[si][0], sy = starts[si][1];
                        double span = Math.Sqrt(starts[si][2]) + 60;
                        double mx = (sx + t[0]) / 2 + (r2.NextDouble() - 0.5) * span * 1.6, my = (sy + t[1]) / 2 + (r2.NextDouble() - 0.5) * span * 1.6;
                        double[][] cand = { new[]{ sx, sy, mx, my }, new[]{ mx, my, t[0], t[1] } };
                        if (HopelessRoad(cand)) continue;
                        double c = RoadCost(cand) + si * 15;
                        if (HopelessRoad(best) || c < bestCost) { bestCost = c; best = cand; }
                    }
            }
            // still runs into a wide lake (no bridge would reach): leave this place without a road rather than draw one into the water
            if (best == null || HopelessRoad(best)) continue;
            nodes.Add(new double[]{ t[0], t[1] });
            for (int gi = 0; gi < 2; gi++)
            {
                var g = best[gi];
                paths.Add(new[]{ g[0], g[1], g[2], g[3], 5.0 });
                double len = Math.Sqrt((g[2] - g[0]) * (g[2] - g[0]) + (g[3] - g[1]) * (g[3] - g[1])), ext = len > 0 ? 8 / len : 0;
                foreach (var run in WaterRuns(g))
                {
                    if (run[3] < 0.5 || run[2] > MaxBridge) continue;   // grazing a shore: no bridge
                    double u0 = Math.Max(0, run[0] - ext), u1 = Math.Min(1, run[1] + ext);
                    bridges.Add(new[]{ g[0] + (g[2] - g[0]) * u0, g[1] + (g[3] - g[1]) * u0, g[0] + (g[2] - g[0]) * u1, g[1] + (g[3] - g[1]) * u1, 7.0 });
                }
            }
        }
        // roads run to each village centre; in non-medium villages, houses standing on the road give way, so the road
        // becomes the village's main street instead of vanishing under roofs (medium villages keep the old look)
        for (int i = genB.Count - 1; i >= 0; i--)
        {
            if (genBsz[i] == 1) continue;
            int hx = (int)genB[i][2], hy = (int)genB[i][3] - 6;
            foreach (var p in paths) { double t; if (SegDist(hx, hy, p[0], p[1], p[2], p[3], out t) < 12) { genB.RemoveAt(i); genBsz.RemoveAt(i); genBv.RemoveAt(i); break; } }
        }
        // facing, first match wins: a house within WaterFaceDist of the water looks out over the nearest water; else a house near
        // a road turns its front to the nearest point of that road; else it faces its village centre.
        // Snapped to the pack's 8 angles (0 = front toward the camera/down, 90 = right, 180 = away, 270 = left).
        for (int i = 0; i < genB.Count; i++)
        {
            double hx = (int)genB[i][2], hy = (int)genB[i][3] - 6, bd = 1e9, tx = 0, ty = 0;
            bool wet = false;
            for (int rr = 4; rr <= WaterFaceDist && !wet; rr += 2)   // growing rings: the first ring that touches water is the nearest
            {
                double sx = 0, sy = 0; int hits = 0;
                for (int k = 0; k < 24; k++) { double a = k * Math.PI / 12, wx = hx + DCos(a) * rr, wy = hy + DSin(a) * rr; if (WaterAt0(wx, wy)) { sx += wx; sy += wy; hits++; } }
                if (hits > 0) { wet = true; tx = sx / hits; ty = sy / hits; }
            }
            if (!wet)
            {
                foreach (var p in paths)
                {
                    double t; double d = SegDist(hx, hy, p[0], p[1], p[2], p[3], out t);
                    if (d < bd) { bd = d; tx = p[0] + (p[2] - p[0]) * t; ty = p[1] + (p[3] - p[1]) * t; }
                }
                if (bd > 45) { tx = genBv[i][0]; ty = genBv[i][1]; }
            }
            double fx = tx - hx, fy = ty - hy;
            genB[i][1] = (fx * fx + fy * fy < 4) ? 0 : FacingAngle(fx, fy);
        }
    }
    public static int WaterFaceDist = 30; // houses this close to water (core px) face the water
    // screen direction (x right, y down) -> nearest pack angle; matches the window-light convention (sin = x, cos = y)
    static int FacingAngle(double fx, double fy)
    {
        double deg = DAtan2(fx, fy) * 180 / Math.PI; if (deg < 0) deg += 360;
        return ((int)NetRound(deg / 45) % 8) * 45;
    }

    // plaza: top-down stone court where the board sits (matches the game board area, map px)
    const double PX = 320, PY = 140, PRX = 212, PRY = 100; // fits the largest board (8x8, step 23x9, centre 320,140) with a margin
    public static bool Plaza = true; // the stone court for a game board is optional
    static double PlazaD(int x, int y) { if (!Plaza) return 99; double dx = (x - PX) / PRX, dy = (y - PY) / PRY; return Math.Sqrt(dx * dx + dy * dy); }

    // Build can run many times in one process (Unity Editor, a game): every piece of per-build state goes back to its
    // start value here. The public tunables (RandomLayout, Seed-related salts, PaletteRule, ...) stay as the host set them.
    // Add any new per-build static field to this list.
    static readonly int[][] TreesStart = CopyRows(Trees);
    static readonly int[] RoofStart = (int[])Roof.Clone();
    static int[][] CopyRows(int[][] a) { var o = new int[a.Length][]; for (int i = 0; i < a.Length; i++) o[i] = (int[])a[i].Clone(); return o; }
    static string sprCacheDir;
    static void ResetState()
    {
        MapW = Math.Max(640, MapW + (MapW & 1)); MapH = Math.Max(360, MapH + (MapH & 1));   // even, never smaller than the core
        W = MapW; H = MapH; OX = (MapW - 640) / 2; OY = (MapH - 360) / 2; downsampled = false;
        px = new int[W * H]; kind = new byte[W * H]; wdist = new float[W * H];
        stamped = new bool[W * H]; sunShadow = new bool[W * H]; treeMask = new bool[W * H]; owner = new int[W * H];
        sunless = null; lightI = null; master = null; curOwner = 0; curObj = 0; objId = new int[W * H]; roadEdge = new bool[W * H]; roadPut = false; objInfos.Clear(); clumpBack = new double[1]; Variant = 0;
        lakes.Clear(); river.Clear(); river2.Clear(); paths.Clear(); bridges.Clear(); genB.Clear();
        manorX = 85; manorY = 84;
        packColors.Clear(); bRects.Clear(); spriteCols.Clear(); spriteColOrder.Clear(); bldCols.Clear(); darkCache.Clear();
        windows.Clear(); windowAng.Clear(); windowObj.Clear();
        for (int i = 0; i < Trees.Length; i++) Array.Copy(TreesStart[i], Trees[i], Trees[i].Length);
        Array.Copy(RoofStart, Roof, Roof.Length);
        if (sprCacheDir != PackDir) { sprCache.Clear(); sprCacheDir = PackDir; }   // sprites only change with the pack
    }

    public static string Build(string outDir, int seed)
    {
        ResetState();
        rnd = new Random(seed);
        // muted overcast palette (desaturate every palette once, so all pixels stay on one fixed palette)
        Func<int, int> desat = c0 => { int l = (R(c0) * 30 + G(c0) * 59 + B(c0) * 11) / 100; return Mix(c0, unchecked((int)0xFF000000) | (l << 16) | (l << 8) | l, 0.2); };
        foreach (var t in Trees) for (int k = 0; k < t.Length; k++) t[k] = desat(t[k]);
        for (int k = 0; k < Roof.Length; k++) Roof[k] = desat(Roof[k]);
        BuildMaster();
        lakes.Clear(); river.Clear(); paths.Clear(); bridges.Clear();
        // composition (original): big lake top-right with an islet, river down the right side into a lake at bottom-left
        lakes.Add(new Blob(560, 40, 120, 62));
        lakes.Add(new Blob(640, 120, 60, 45));
        lakes.Add(new Blob(40, 345, 150, 60));
        lakes.Add(new Blob(-20, 250, 50, 40));
        // extended canvas (phones): more lakes and river around the original layout, all in core coordinates
        lakes.Add(new Blob(420, -175, 190, 58));   // north lake (portrait top)
        lakes.Add(new Blob(-110, -40, 70, 90));    // north-west pond
        lakes.Add(new Blob(260, 560, 300, 95));    // south lake (portrait bottom)
        lakes.Add(new Blob(720, 470, 110, 120));   // south-east bay
        lakes.Add(new Blob(-130, 430, 90, 70));    // south-west pond
        lakes.Add(new Blob(740, 60, 60, 90));      // east edge water (wide screens)
        double[][] rv = { new double[]{ 560, 80, 24 }, new double[]{ 562, 150, 22 }, new double[]{ 580, 215, 22 }, new double[]{ 540, 290, 26 }, new double[]{ 410, 325, 28 }, new double[]{ 290, 345, 30 }, new double[]{ 170, 340, 34 } };
        double[][] rv2 = { new double[]{ 290, 345, 26 }, new double[]{ 330, 420, 22 }, new double[]{ 300, 500, 26 } }; // river down to the south lake
        river.AddRange(rv); river2.Clear(); river2.AddRange(rv2);
        // paths: manor (top-left) -> plaza -> bridge -> east; plaza -> village (bottom-left)
        paths.Add(new double[]{ 95, 92, 170, 110, 5 });
        paths.Add(new double[]{ 170, 110, 230, 120, 5 });
        paths.Add(new double[]{ 410, 125, 470, 165, 5 });
        paths.Add(new double[]{ 470, 175, 565, 210, 5 });
        paths.Add(new double[]{ 597, 226, 640, 240, 5 });
        paths.Add(new double[]{ 250, 165, 215, 230, 5 });
        paths.Add(new double[]{ 215, 230, 160, 280, 5 });
        paths.Add(new double[]{ 160, 280, 110, 300, 4 });
        bridges.Add(new double[]{ 562, 206, 600, 228, 7 });
        bridges.Add(new double[]{ 296, 385, 352, 392, 7 });         // across the south river
        paths.Add(new double[]{ 300, 40, 330, -40, 5 }); paths.Add(new double[]{ 330, -40, 360, -105, 5 });   // plaza -> north lake hamlet
        paths.Add(new double[]{ 215, 230, 250, 300, 5 }); paths.Add(new double[]{ 250, 300, 296, 386, 4 });   // down to the south bridge
        paths.Add(new double[]{ 352, 392, 420, 440, 5 }); paths.Add(new double[]{ 420, 440, 470, 455, 4 });   // south-east hamlet
        paths.Add(new double[]{ 600, 240, 700, 300, 4 });

        if (RandomLayout) GenLayout(new Random(seed * 31 + 5));
        // 1. kinds
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int i = y * W + x; byte k = 0;
            int X = x - OX, Y = y - OY; if (IsWaterShape(X, Y)) k = 1;
            double pd = PlazaD(X, Y);
            if (pd < 1.0 + (Fbm(x * 0.08, y * 0.08, 5, 2) - 0.5) * 0.08) k = 2;
            else if (k == 0 && pd < 1.18) k = 4;
            if (k == 0 || k == 4)
                foreach (var p in paths) { double t; double d = SegDist(X, Y, p[0], p[1], p[2], p[3], out t); if (d < p[4] * 0.5 + (Fbm(x * 0.2, y * 0.2, 9, 2) - 0.5) * 1.6) { k = 3; break; } }
            kind[i] = k;
        }
        // rule: no dot-like specks. Land bits in the water (and puddles in the land) smaller than a minimum area are removed,
        // and land that is too thin to read (narrower than MinLandWidth) is eroded away.
        RemoveSpecks();
        // 2. distance to water for land (cheap brute within 6px)
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int i = y * W + x; if (kind[i] == 1) { wdist[i] = 0; continue; }
            float best = 7;
            for (int dy = -6; dy <= 6; dy++) for (int dx = -6; dx <= 6; dx++)
            {
                int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= W || yy >= H) continue;
                if (kind[yy * W + xx] == 1) { float d = (float)Math.Sqrt(dx * dx + dy * dy); if (d < best) best = d; }
            }
            wdist[i] = best;
        }
        // 3. base paint
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int i = y * W + x; int c;
            double dth = Dither(x, y);
            if (kind[i] == 1)
            {
                // depth from shore + cloud reflections (horizontally stretched)
                double depth = 0; // lighter near shore
                float near = 99; for (int dy = -4; dy <= 4; dy++) for (int dx = -4; dx <= 4; dx++) { int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= W || yy >= H) continue; if (kind[yy * W + xx] != 1) { float d = (float)Math.Sqrt(dx * dx + dy * dy); if (d < near) near = d; } }
                depth = near > 4 ? 1 : near / 4.0;
                // rule: the surface itself is ONE colour; only reflections (clouds, objects) change it
                int lv = 2; c = Water[lv];
                // cloud reflections: large soft shapes, stretched horizontally, two lighter steps with ragged edges
                if (StaticClouds) // off when the game draws moving cloud reflections instead
                {
                    double cl = Fbm(x * 0.006 + 3.1, y * 0.016, 33, 4) + (Fbm(x * 0.05, y * 0.12, 35, 2) - 0.5) * 0.08;
                    if (cl > 0.52) c = Water[3];
                    if (cl > 0.58) c = Water[4];
                    if (cl > 0.64) c = Water[5];
                }
                // (no ripple glints: after the 2x reduction they turn into 1-2 dot specks that read as tiny islands)
                // shadow band right under land (oblique bank drop) + soft tree reflection below shores
                for (int k = 1; k <= 3; k++) if (y - k >= 0 && kind[(y - k) * W + x] != 1) { c = Mix(c, Water[0], 0.6 - k * 0.12); break; }
                // light foam rim along sandy edges (water side, not under a bank face)
                if (near <= 1.01 && !(y > 0 && kind[(y - 1) * W + x] != 1)) c = Mix(c, C("#8d98a6"), 0.45);
            }
            else
            {
                double g = Fbm(x * 0.03, y * 0.03, 3, 4), g2 = Fbm(x * 0.11, y * 0.11, 4, 2);
                int lv = (int)Math.Floor(g * 4.6 - 0.6 + (g2 - 0.5) * 0.8 + (dth - 0.5) * 0.3); lv = Math.Max(0, Math.Min(3, lv));
                c = Ground[lv];
                if (Fbm(x * 0.022, y * 0.022, 7, 3) > 0.53) { int gl = Math.Max(0, Math.Min(2, lv - 1)); c = Grass[gl]; }
                if (kind[i] == 3) c = Fbm(x * 0.06, y * 0.06, 4, 2) > 0.56 ? PathC[1] : PathC[2]; // paths: clearly lighter than the ground
                if (kind[i] == 4) c = Mix(c, Ground[3], 0.25);
                if (kind[i] == 2)
                {
                    // irregular natural flagstones (jittered Voronoi, squashed vertically for the oblique view)
                    double best = 1e9, second = 1e9; int bx = 0, by = 0;
                    int cx0 = (int)Math.Floor(x / 16.0), cy0 = (int)Math.Floor(y / 10.0);
                    for (int oy = -1; oy <= 1; oy++) for (int ox = -1; ox <= 1; ox++)
                    {
                        int gx = cx0 + ox, gy = cy0 + oy;
                        double sx = (gx + 0.15 + Hash(gx, gy, 71) * 0.7) * 16.0, sy = (gy + 0.15 + Hash(gx, gy, 72) * 0.7) * 10.0;
                        double ddx = (x - sx) / 16.0, ddy = (y - sy) / 10.0, d = ddx * ddx + ddy * ddy;
                        if (d < best) { second = best; best = d; bx = gx; by = gy; } else if (d < second) second = d;
                    }
                    bool joint = Math.Sqrt(second) - Math.Sqrt(best) < 0.11;
                    double h = Hash(bx, by, 77);
                    int sl = (int)(h * 2.6); c = Mix(Stone[Math.Min(3, sl)], Ground[1], 0.3 + Hash(bx, by, 78) * 0.25);
                    // per-stone light: upper-left edge brighter, lower edge darker (slight bevel)
                    if (!joint && Math.Sqrt(second) - Math.Sqrt(best) < 0.18) c = Mul(c, 0.86);
                    if (joint) c = Fbm(x * 0.15, y * 0.15, 8, 2) > 0.5 ? Grass[0] : Mul(Stone[0], 0.85);
                    double pd = PlazaD(x - OX, y - OY);
                    // worn, grass-eaten rim and moss patches; a few missing stones
                    double moss = Fbm(x * 0.045, y * 0.06, 12, 3) + (pd - 0.6) * 0.5;
                    if (!joint && moss > 0.62) c = Grass[1];
                    if (Hash(bx, by, 79) < 0.05) c = Ground[1];
                    if (pd > 0.95) c = Mix(c, Grass[0], 0.5);
                }
                // banks
                float wd = wdist[i];
                if (wd <= 1.5) c = Mud;
                else if (wd <= 3.2) c = (Fbm(x * 0.25, y * 0.25, 5, 2) < 0.5 ? Sand : Sand2);
                else if (wd <= 4.5 && Fbm(x * 0.2, y * 0.2, 6, 2) < 0.45) c = Bank;
                // fields near the village: furrowed plots
                if (kind[i] == 0 && InField(x - OX, y - OY)) { int f = FieldId(x - OX, y - OY); int[] fc = FieldCols[f % FieldCols.Length]; c = ((y + (f & 1)) % 3 == 0) ? fc[0] : fc[1]; }
            }
            px[i] = c;
        }
        // bank face: land pixel with water directly below gets a dark earth face (oblique height)
        for (int y = 0; y < H - 1; y++) for (int x = 0; x < W; x++)
        {
            int i = y * W + x; if (kind[i] == 1) continue;
            if (kind[(y + 1) * W + x] == 1) { px[i] = C("#3d382e"); if (y > 0 && kind[(y - 1) * W + x] != 1) px[(y - 1) * W + x] = C("#55503f"); }
        }

        // terrain is done: lock it to the palette and clean stray pixels before objects go on top
        Quantize(); Downsample(); CleanOrphans();
        BlendEdges(); CleanOrphans(); PathEdges();

        // 4. objects (y-sorted). Pack sprites keep their own colours; my own drawing uses the terrain palette.
        var objs = new List<KeyValuePair<double, Action>>();
        FitBridgesToLand();   // planned on the raw water shape: stretch ends that ended up over water to the final shore
        foreach (var b in bridges) { var bb = b; objs.Add(new KeyValuePair<double, Action>(Math.Max(b[1], b[3]), () => DrawBridge(bb))); }
        // manor = the focal point: a compact walled castle cluster on the upper left, open ground around it
        int mX = manorX, mY = manorY; objs.Add(new KeyValuePair<double, Action>(mY - 18, () => DrawCourt(mX - 29, mY - 18, mX + 29, mY + 18)));
        var blds = new List<object[]>();
        Action<string, int, int, int> AddB = (n, a, x, y) => blds.Add(new object[]{ n, a, x, y });
        AddB("buildings/island_tower", 0, mX - 27, mY - 14); AddB("buildings/island_tower", 0, mX + 27, mY - 14);
        AddB("buildings/warehouse", 0, mX, mY - 8);
        AddB("buildings/central_keep", 0, mX, mY + 14);
        AddB("buildings/island_tower", 0, mX - 27, mY + 20); AddB("buildings/island_tower", 0, mX + 27, mY + 20);
        if (RandomLayout) { foreach (var g in genB) blds.Add(g); AddB("buildings/cottage_front", 0, mX - 20, mY + 44); AddB("buildings/cottage_angled", 45, mX + 6, mY + 50); AddB("buildings/warehouse", 0, mX + 30, mY + 44); }
        else {
        // houses gathered outside the gate along the road
        AddB("buildings/cottage_front", 0, 52, 128); AddB("buildings/cottage_angled", 315, 76, 134); AddB("buildings/warehouse", 0, 96, 142);
        AddB("buildings/cottage_front", 0, 30, 140); AddB("buildings/cottage_angled", 45, 56, 152); AddB("buildings/cottage_front", 0, 80, 158);
        // lakeside village (bottom-left): tight cluster along the path down to the shore
        int[][] vil = { new[]{ 118, 286 }, new[]{ 132, 298 }, new[]{ 150, 290 }, new[]{ 168, 300 }, new[]{ 144, 272 }, new[]{ 162, 262 }, new[]{ 180, 276 }, new[]{ 196, 292 }, new[]{ 186, 256 }, new[]{ 210, 268 }, new[]{ 104, 300 }, new[]{ 224, 290 } };
        string[] vn = { "buildings/cottage_front", "buildings/cottage_angled", "buildings/cottage_front", "buildings/warehouse", "buildings/cottage_front", "buildings/cottage_angled", "buildings/sawmill_repaired", "buildings/cottage_front", "buildings/cottage_front", "buildings/cottage_angled", "buildings/coastal_outbuilding", "buildings/cottage_front" };
        for (int k = 0; k < vil.Length; k++) AddB(vn[k], (k % 4 == 1) ? 315 : 0, vil[k][0], vil[k][1]);
        AddB("buildings/island_tower", 0, 578, 48); AddB("buildings/coastal_outbuilding", 0, 594, 52);
        AddB("buildings/cottage_front", 0, 598, 262); AddB("buildings/sawmill_damaged", 45, 620, 248); AddB("buildings/cottage_angled", 0, 588, 300); AddB("buildings/cottage_front", 0, 612, 292);
        // hamlets in the extended area
        int[][] north = { new[]{ 340, -110 }, new[]{ 362, -100 }, new[]{ 384, -112 }, new[]{ 318, -96 }, new[]{ 404, -96 } };
        foreach (var v in north) AddB(Hash(v[0], v[1], 3) < 0.5 ? "buildings/cottage_front" : "buildings/cottage_angled", 0, v[0], v[1]);
        AddB("buildings/island_tower", 0, 455, -120);
        int[][] southE = { new[]{ 430, 452 }, new[]{ 452, 462 }, new[]{ 476, 450 }, new[]{ 444, 476 }, new[]{ 470, 480 }, new[]{ 498, 468 } };
        foreach (var v in southE) AddB(Hash(v[0], v[1], 4) < 0.6 ? "buildings/cottage_front" : "buildings/warehouse", 0, v[0], v[1]);
        AddB("buildings/sawmill_repaired", 0, 520, 448);
        int[][] west = { new[]{ -70, 160 }, new[]{ -50, 172 }, new[]{ -88, 180 } };
        foreach (var v in west) AddB("buildings/cottage_front", 0, v[0], v[1]);
        AddB("buildings/coastal_outbuilding", 0, 700, 350); AddB("buildings/cottage_angled", 45, 724, 330);
        }
        foreach (var bd in blds) { var o = bd; objs.Add(new KeyValuePair<double, Action>((int)o[3], () => Stamp((string)o[0], (int)o[1], (int)o[2], (int)o[3], true))); }
        Func<double, double, bool> nearHouse = (x, y) => { foreach (var o in blds) { int bx2 = (int)o[2], by2 = (int)o[3]; if (Math.Abs(x - bx2) < 13 && y > by2 - 16 && y < by2 + 5) return true; } return false; };
        Func<double, double, bool> nearPath = (x, y) => { foreach (var p in paths) { double t; if (SegDist(x, y, p[0], p[1], p[2], p[3], out t) < 4) return true; } foreach (var b in bridges) { double t; if (SegDist(x, y, b[0], b[1], b[2], b[3], out t) < 6) return true; } return false; };
        Func<double, double, bool> focalClear = (x, y) => x > mX - 35 && x < mX + 35 && y > mY - 24 && y < mY + 24; // manor court only
        // props
        var props = new List<object[]>();
        props.Add(new object[]{ "props/square_well", 0, 160, 282 });
        props.Add(new object[]{ "props/log_pile", 0, 236, 306 }); props.Add(new object[]{ "props/log_pile", 90, 632, 262 });
        props.Add(new object[]{ "props/tree_stump", 0, 246, 314 }); props.Add(new object[]{ "props/tree_stump", 135, 626, 276 });
        props.Add(new object[]{ "props/broken_fence", 0, 250, 284 }); props.Add(new object[]{ "props/broken_fence", 45, 266, 256 }); props.Add(new object[]{ "props/broken_fence", 0, 578, 342 });
        props.Add(new object[]{ "props/ruined_wall", 0, 168, 98 }); props.Add(new object[]{ "props/ruined_wall", 45, 470, 92 }); props.Add(new object[]{ "props/ruined_wall", 315, 196, 150 }); props.Add(new object[]{ "props/ruined_wall", 135, 452, 152 });
        props.Add(new object[]{ "props/path_debris", 0, 238, 168 }); props.Add(new object[]{ "props/path_debris", 90, 408, 128 });
        int[][] boulders = { new[]{ 300, 182 }, new[]{ 372, 180 }, new[]{ 488, 128 }, new[]{ 30, 200 }, new[]{ 540, 262 }, new[]{ 262, 222 } };
        for (int k = 0; k < boulders.Length; k++) props.Add(new object[]{ "props/mossy_boulder", Angles[k % 8], boulders[k][0], boulders[k][1] });
        for (int k = 0; k < 90; k++)
        {
            int x = rnd.Next(8, 632), y = rnd.Next(8, 352); int kk = kind[(y / 2) * W + x / 2];
            if (kk != 0 && kk != 4) continue; if (wdist[(y / 2) * W + x / 2] < 3 || InField(x, y) || nearHouse(x, y) || nearPath(x, y)) continue;
            string nm = k % 3 == 0 ? "vegetation/fern" : (k % 3 == 1 ? "vegetation/dry_grass" : "vegetation/shrub");
            props.Add(new object[]{ nm, Angles[rnd.Next(8)], x, y });
        }
        props.Clear(); // rule: only buildings and trees as objects
        foreach (var pr in props) { var o = pr; int fx = (int)o[2], fy = (int)o[3]; if (fx < 0 || fy < 0 || fx >= 640 || fy >= 360 || kind[(fy / 2) * W + fx / 2] == 1) continue; objs.Add(new KeyValuePair<double, Action>(fy, () => Stamp((string)o[0], (int)o[1], fx, fy, ((string)o[0]).StartsWith("props")))); }

        // trees (trial 4 look): dense jittered grid with a density mask; species from the clustered autumn field
        var trees = new List<double[]>();
        for (int gy = -OY - 8; gy < MapH - OY + 8; gy += 8) for (int gx = -OX - 8; gx < MapW - OX + 8; gx += 8)
        {
            double x = gx + rnd.NextDouble() * 8, y = gy + rnd.NextDouble() * 8;
            int xi = ((int)x + OX) / 2, yi = ((int)y + OY) / 2; if (xi < 0 || yi < 0 || xi >= W || yi >= H) { if (rnd.NextDouble() < 0.6) trees.Add(new[]{ x, y }); continue; }
            int k = kind[yi * W + xi]; if (k == 1 || k == 2 || k == 3) continue;
            if (wdist[yi * W + xi] < 2.5) continue;
            double pd = PlazaD((int)x, (int)y);
            double dens = Fbm(x * 0.018, y * 0.018, 21, 3);
            double want = 0.05 + (dens - 0.42) * 2.6 + (Plaza ? Math.Min(0.55, (pd - 1.15) * 0.7) : 0.3);
            if (Fbm(x * 0.04, y * 0.04, 23, 2) < 0.36) want -= 0.7;
            if (k == 4) want -= 0.6;
            if (nearHouse(x, y) || InField((int)x, (int)y) || nearPath(x, y) || focalClear(x, y)) continue;
            if (rnd.NextDouble() < want) trees.Add(new[]{ x, y });
        }
        foreach (var t in trees)
        {
            int fx = (int)NetRound(t[0]), fy = (int)NetRound(t[1]);
            string nm = TreeSprite(t[0], t[1]); int ang = Angles[(int)(Hash(fx, fy, 91) * 8) & 7];
            int vr = TreeVariant(nm, t[0], t[1]);
            objs.Add(new KeyValuePair<double, Action>(fy, () => { Variant = vr; Stamp(nm, ang, fx, fy, true); Variant = 0; }));
        }
        SortNetFx(objs, (p, q) => p.Key.CompareTo(q.Key));   // same tie order in every host (see SortNetFx)
        foreach (var o in objs) o.Value();
        OutlineClusters(110); // trial 4: one outline around each clump of objects, none inside
        
        InnerShade();
        ToneMatch(); // test: shift water / trees / ground toward the game's current background colours
        if (PaletteRule) ReducePalette(0); // fixed palette rule: terrain 24 + trees 36, building colours kept
        Save(System.IO.Path.Combine(outDir, "lake_map_sharp_3x.png"), 6);
        SaveLayers(outDir);
        if (Focus) FocusBlur();
        SaveLights(outDir); SaveCloudData(outDir); SaveConditions(outDir);
        var houses = blds;

        var dir = outDir;   // the image adapter creates the folder on its first save
        Save(System.IO.Path.Combine(dir, "lake_map_native.png"), 1);
        Save(System.IO.Path.Combine(dir, "lake_map_1x.png"), 2);
        Save(System.IO.Path.Combine(dir, "lake_map_3x.png"), 6);
        return "colors " + ColorCount() + ", ok " + trees.Count + " trees, " + houses.Count + " buildings";
    }

    // ---------- Lakeside Village pack sprites (64x64 cells, 2x2 pixel blocks -> 32x32 native, pivot (16,23)) ----------
    public static string PackDir = null;
    class Spr { public int w, h; public int[] p; }
    static Dictionary<string, Spr> sprCache = new Dictionary<string, Spr>();
    static readonly int[] Angles = { 0, 45, 90, 135, 180, 225, 270, 315 };
    static Spr GetSpr(string name, int angle)
    {
        string key = name + "/" + angle.ToString("000"); Spr s;
        if (sprCache.TryGetValue(key, out s)) return s;
        string path = System.IO.Path.Combine(PackDir, name.Replace('/', System.IO.Path.DirectorySeparatorChar), angle.ToString("000") + ".png");
        int bw, bh; var b = Img.Load(path, out bw, out bh);
        s = new Spr { w = bw / 2, h = bh / 2 }; s.p = new int[s.w * s.h];
        for (int y = 0; y < s.h; y++) for (int x = 0; x < s.w; x++) { int c = b[(y * 2) * bw + x * 2]; s.p[y * s.w + x] = ((c >> 24) & 255) < 128 ? 0 : c | unchecked((int)0xFF000000); }
        sprCache[key] = s; return s;
    }
    static List<int> packColors = new List<int>();
    // stamp at map point (x,y) = sprite foot pivot; optional drop shadow on the terrain (lower-right, palette darkening)
    public static bool PaletteRule = true;
    public static int Variant = 0; // per-tree colour variant set by the caller
    static double TintAmount(int c) { double l = R(c) * 0.3 + G(c) * 0.59 + B(c) * 0.11; return Math.Max(0.15, Math.Min(1, (l - 55) / 80.0)); }
    static int Tint(int c, int v)
    {
        switch (v)
        {
            case 1: return Lift(c, 1.16);                                  // lighter
            case 2: return Lift(c, 0.8);                                   // darker
            case 3: { int r = R(c), g = G(c), b = B(c); return unchecked((int)0xFF000000) | (Math.Min(255, (int)(r * 0.9)) << 16) | (Math.Min(255, (int)(g * 0.96)) << 8) | Math.Min(255, (int)(b * 1.06)); } // slightly cooler and darker, muted (no bright teal)
            case 4: { int r = R(c), g = G(c), b = B(c); int t = unchecked((int)0xFF000000) | (Math.Min(255, (int)(r * 1.08)) << 16) | (Math.Min(255, (int)(g * 0.86)) << 8) | Math.Min(255, (int)(b * 0.78)); return Mix(c, t, TintAmount(c)); }  // orange (weaker on dark shades so rims do not turn red)
            case 5: { int r = R(c), g = G(c), b = B(c); int t = unchecked((int)0xFF000000) | (Math.Min(255, (int)(r * 0.86)) << 16) | (Math.Min(255, (int)(g * 0.72)) << 8) | Math.Min(255, (int)(b * 0.64)); return Mix(c, t, TintAmount(c)); }  // warm brown, not red
            case 6: { int r = R(c), g = G(c), b = B(c); return unchecked((int)0xFF000000) | (Math.Min(255, (int)(r * 1.14)) << 16) | (Math.Min(255, (int)(g * 1.04)) << 8) | Math.Min(255, (int)(b * 0.7)); }  // olive / warmer green
        }
        return c;
    }
    static void Stamp(string name, int angle, int x, int y, bool shadow)
    {
        var s = GetSpr(name, angle); int ox = (x + OX) / 2 - 16, oy = (y + OY) / 2 - 23;
        int fx = (x + OX) / 2, fy = (y + OY) / 2;
        // rule: objects stand on land only (foot and both foot corners must be land; off-map feet are allowed at the border)
        if (fx >= 0 && fy >= 0 && fx < W && fy < H)
            for (int dx = -2; dx <= 2; dx += 2) { int qx = Math.Max(0, Math.Min(W - 1, fx + dx)); if (kind[fy * W + qx] == 1) return; }
        // every stamped object gets an id in draw order; its pixels are tagged with it (objId) for the object layer export
        curObj = objInfos.Count + 1;
        objInfos.Add(new ObjInfo { name = name, angle = angle, variant = Variant, footX = fx, footY = fy });
        // rule: objects near the water are mirrored as ONE flat colour per object (slightly different per object)
        int waterBelow = -1;
        for (int k = 1; k <= 6 && fy + k < H; k++) if (fx >= 0 && fx < W && fy + k >= 0 && kind[(fy + k) * W + fx] == 1) { waterBelow = k; break; }
        if (waterBelow > 0)
        {
            int[] refl = name.StartsWith("buildings") ? new[]{ Water[3], Water[4], C("#5f6a78") } : new[]{ Water[0], Water[1], C("#2f3f3c"), C("#34403f") };
            int rc = refl[(int)(Hash(x, y, 97) * refl.Length) % refl.Length];
            for (int sy = 0; sy <= 23; sy++) for (int sx = 0; sx < s.w; sx++)
            {
                if (s.p[sy * s.w + sx] == 0) continue;
                int ty = fy + (23 - sy) + 1, tx = ox + sx;
                
                if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue;
                int i = ty * W + tx; if (kind[i] != 1 || stamped[i]) continue;
                px[i] = rc;
            }
        }
        if (shadow)
            for (int sy = 0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++)
            {
                if (s.p[sy * s.w + sx] == 0) continue;
                int tx = ox + sx + 2, ty = oy + 23 + (sy - 23) / 3 + 2; // squashed footprint, offset lower-right
                if (sy < 23 - 9) continue;
                if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue; int i = ty * W + tx;
                if (!stamped[i]) { px[i] = Darker(px[i]); sunShadow[i] = true; }
            }
        for (int sy = 0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++)
        {
            int c = s.p[sy * s.w + sx]; if (c == 0) continue;
            int tx = ox + sx, ty = oy + sy; if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue;
            if (Variant != 0 && name.StartsWith("vegetation")) c = Tint(c, Variant);
            if (name.StartsWith("vegetation/tree"))
            {
                // crown volume that survives overlap: lit rim on the upper-left, shaded rim along the bottom
                bool up = sy == 0 || s.p[(sy - 1) * s.w + sx] == 0, left = sx == 0 || s.p[sy * s.w + sx - 1] == 0;
                bool down = sy == s.h - 1 || s.p[(sy + 1) * s.w + sx] == 0, down2 = sy >= s.h - 2 || s.p[(sy + 2) * s.w + sx] == 0;
                if (up || (left && !down)) c = Lift(c, 1.22);
                else if (down) c = Lift(c, 0.62);
                else if (down2) c = Lift(c, 0.8);
            }
            px[ty * W + tx] = c; stamped[ty * W + tx] = true; owner[ty * W + tx] = curOwner; objId[ty * W + tx] = curObj; AddSpriteCol(c);
            if (name.StartsWith("buildings")) { bldCols.Add(c); treeMask[ty * W + tx] = false; if (s.p[sy * s.w + sx] == WindowCol) { windows.Add(ty * W + tx); windowAng.Add(angle); windowObj.Add(curObj); } }
            else if (name.StartsWith("vegetation/tree")) treeMask[ty * W + tx] = true;
        }
        if (name.StartsWith("buildings"))
        {
            // footprint on screen (native px) for the side/back window lights
            int x0 = 999, x1 = -1, y0 = 999, y1 = -1;
            for (int sy = 0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++) if (s.p[sy * s.w + sx] != 0) { x0 = Math.Min(x0, sx); x1 = Math.Max(x1, sx); y0 = Math.Min(y0, sy); y1 = Math.Max(y1, sy); }
            if (x1 >= 0) bRects.Add(new[]{ ox + x0, oy + y0, ox + x1, oy + y1, x + y * 7, curObj });
        }
    }
    static List<int[]> bRects = new List<int[]>(); // x0,y0,x1,y1,seed,owner object id
    public static bool StaticClouds = false;
    // ---------- moving clouds (game side): water mask + a tileable cloud texture ----------
    // The clouds themselves are never drawn. The game scrolls cloud_tile over the map: on land it darkens (shadow),
    // on water (mask) it lightens faintly (reflection). Both use the same texture, so shadow and reflection move together.
    // ---------- object layers (for game engines): terrain without objects + every building and tree on its own ----------
    // The flat map stays the reference picture. Drawing layer_terrain_native.png, then every object in `order` (draw
    // order) at (x, y), gives back the sharp lake_map_native.png pixel for pixel. Pixels an object lost to an object
    // drawn later stay transparent in it: that later object always covers the spot. A clump's outline ring belongs to
    // the object it outlines. Ground-level things (roads, bridges, the manor court) stay in the terrain.
    struct ObjInfo { public string name; public int angle, variant, footX, footY; }
    static List<ObjInfo> objInfos = new List<ObjInfo>();
    static int curObj; static int[] objId = new int[W * H];
    public static void SaveLayers(string dir)
    {
        int n = objInfos.Count;
        var bx0 = new int[n + 1]; var by0 = new int[n + 1]; var bx1 = new int[n + 1]; var by1 = new int[n + 1];
        for (int k = 0; k <= n; k++) { bx0[k] = int.MaxValue; by0[k] = int.MaxValue; bx1[k] = -1; by1[k] = -1; }
        for (int i = 0; i < W * H; i++)
        {
            int id = objId[i]; if (id <= 0) continue; int x = i % W, y = i / W;
            if (x < bx0[id]) bx0[id] = x; if (x > bx1[id]) bx1[id] = x; if (y < by0[id]) by0[id] = y; if (y > by1[id]) by1[id] = y;
        }
        // roads: path pixels, their worn 1px edge, bridge decks (and a bridge's outline ring), where no object covers them.
        // Court and boat pixels drawn over a path are not road.
        var road = new bool[W * H];
        for (int i = 0; i < W * H; i++) road[i] = objId[i] == 0 && (roadEdge[i] || (kind[i] == 3 && !stamped[i]));
        // terrain: object and road pixels take the nearest plain-ground pixel of the same kind (a road takes nearby land,
        // any kind if none is near). Hidden under the objects and roads in the game; it shows only if one is turned off.
        var ter = (int[])px.Clone();
        // the same ground with the daylight drop shadows lifted (night, rain, under a lamp: see SunlessGround)
        var bare = SunlessGround(); var terSun = (int[])bare.Clone();
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int j = y * W + x; if (objId[j] <= 0 && !road[j]) continue;
            int any = -1, same = -1;
            for (int r = 1; r <= 24 && same < 0; r++)
                for (int dy = -r; dy <= r && same < 0; dy++) for (int dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                    int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                    int q = ny * W + nx; if (objId[q] > 0 || road[q] || roadEdge[q] || kind[q] == 3) continue;
                    if (any < 0) any = q;
                    bool match = kind[j] == 3 ? (kind[q] == 0 || kind[q] == 4) : kind[q] == kind[j];
                    if (match) { same = q; break; }
                }
            int src = same >= 0 ? same : any; if (src >= 0) { ter[j] = px[src]; terSun[j] = bare[src]; }
        }
        Img.Save(System.IO.Path.Combine(dir, "layer_terrain_native.png"), W, H, ter);
        Img.Save(System.IO.Path.Combine(dir, "layer_terrain_sunless_native.png"), W, H, terSun);
        var roadPx = new int[W * H]; var roadSun = new int[W * H];
        for (int i = 0; i < W * H; i++) if (road[i]) { roadPx[i] = px[i]; roadSun[i] = bare[i]; }
        Img.Save(System.IO.Path.Combine(dir, "layer_roads_native.png"), W, H, roadPx);
        Img.Save(System.IO.Path.Combine(dir, "layer_roads_sunless_native.png"), W, H, roadSun);
        // the road network as data: every road and bridge segment in native map px (centre line and width)
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var rs = new System.Text.StringBuilder();
        rs.Append("# Dot Map Maker road network: native px, origin = top-left of the map. Segments that share an end point are joined.\n");
        rs.Append("type,x0,y0,x1,y1,width\n");
        foreach (var p in paths)
            rs.Append("road,").Append(((p[0] + OX) / 2).ToString("0.##", ci)).Append(',').Append(((p[1] + OY) / 2).ToString("0.##", ci)).Append(',')
              .Append(((p[2] + OX) / 2).ToString("0.##", ci)).Append(',').Append(((p[3] + OY) / 2).ToString("0.##", ci)).Append(',').Append((p[4] / 2).ToString("0.##", ci)).Append('\n');
        foreach (var b in bridges)
            rs.Append("bridge,").Append(((b[0] + OX) / 2).ToString("0.##", ci)).Append(',').Append(((b[1] + OY) / 2).ToString("0.##", ci)).Append(',')
              .Append(((b[2] + OX) / 2).ToString("0.##", ci)).Append(',').Append(((b[3] + OY) / 2).ToString("0.##", ci)).Append(',').Append((b[4] / 2).ToString("0.##", ci)).Append('\n');
        Img.SaveText(System.IO.Path.Combine(dir, "layer_roads.csv"), rs.ToString());
        // atlas: shelf packing, tallest first, 1 px gaps
        var ids = new List<int>();
        for (int k = 1; k <= n; k++) if (bx1[k] >= 0) ids.Add(k);
        SortNetFx(ids, (a, b) => { int ha = by1[a] - by0[a], hb = by1[b] - by0[b]; return ha != hb ? hb.CompareTo(ha) : a.CompareTo(b); });
        const int AW = 2048; int cx = 1, cy = 1, rowH = 0; var ax = new int[n + 1]; var ay = new int[n + 1];
        foreach (int k in ids)
        {
            int w = bx1[k] - bx0[k] + 1, h = by1[k] - by0[k] + 1;
            if (cx + w + 1 > AW) { cx = 1; cy += rowH + 1; rowH = 0; }
            ax[k] = cx; ay[k] = cy; cx += w + 1; if (h > rowH) rowH = h;
        }
        int AH = cy + rowH + 1;
        var atlas = new int[AW * AH];
        for (int i = 0; i < W * H; i++)
        {
            int id = objId[i]; if (id <= 0) continue; int x = i % W, y = i / W;
            atlas[(ay[id] + y - by0[id]) * AW + ax[id] + x - bx0[id]] = px[i];
        }
        Img.Save(System.IO.Path.Combine(dir, "layer_objects_atlas.png"), AW, AH, atlas);
        // live lights: what each pixel does to light (red = tree, green = building), per object in the atlas layout and
        // for the rest of the map; plus every light source relative to its building's foot (see LightEmitters)
        var occ = LightOccluders();
        var occAtlas = new int[AW * AH]; var occTer = new int[W * H];
        for (int i = 0; i < W * H; i++)
        {
            if (occ[i] == 0) continue; int code = occ[i] == 1 ? unchecked((int)0xFFFF0000) : unchecked((int)0xFF00FF00);
            int id = objId[i]; int x = i % W, y = i / W;
            if (id > 0 && stamped[i]) occAtlas[(ay[id] + y - by0[id]) * AW + ax[id] + x - bx0[id]] = code; else occTer[i] = code;
        }
        Img.Save(System.IO.Path.Combine(dir, "layer_objects_occ.png"), AW, AH, occAtlas);
        Img.Save(System.IO.Path.Combine(dir, "layer_terrain_occ.png"), W, H, occTer);
        var ls = new System.Text.StringBuilder();
        ls.Append("# Dot Map Maker light sources. kind 0: a visible window (x,y = the window pixel, angle = facing). kind 1: a hidden wall's\n");
        ls.Append("# window (light leaves x,y along dirx,diry at strength; rx0..ry1 = its building's box, unlit). x,y,rx0..ry1 are relative to\n");
        ls.Append("# the owner's foot (order = owner object); absX,absY = the source on the map as generated.\n");
        ls.Append("order,kind,x,y,angle,dirx,diry,strength,rx0,ry0,rx1,ry1,absX,absY\n");
        var lci = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var e in LightEmitters(true))
        {
            int o = (int)e[11]; if (o <= 0 || o > objInfos.Count) continue; var fo = objInfos[o - 1];
            ls.Append(o).Append(',').Append((int)e[0]).Append(',').Append(e[1] - fo.footX).Append(',').Append(e[2] - fo.footY).Append(',').Append((int)e[3]).Append(',')
              .Append(e[4].ToString(lci)).Append(',').Append(e[5].ToString(lci)).Append(',').Append(e[6].ToString(lci)).Append(',')
              .Append(e[0] > 0.5 ? (e[7] - fo.footX).ToString(lci) : "0").Append(',').Append(e[0] > 0.5 ? (e[8] - fo.footY).ToString(lci) : "0").Append(',')
              .Append(e[0] > 0.5 ? (e[9] - fo.footX).ToString(lci) : "0").Append(',').Append(e[0] > 0.5 ? (e[10] - fo.footY).ToString(lci) : "0").Append(',')
              .Append(e[1]).Append(',').Append(e[2]).Append('\n');
        }
        Img.SaveText(System.IO.Path.Combine(dir, "layer_lights.csv"), ls.ToString());
        // the table: one row per object, in draw order
        var sb = new System.Text.StringBuilder();
        sb.Append("# Dot Map Maker object layer: native px, origin = top-left of the map. Draw the terrain, then the objects by order.\n");
        sb.Append("# x,y,w,h = the object's box on the map; atlasX,atlasY = the same box in layer_objects_atlas.png; footX,footY = where it stands.\n");
        sb.Append("order,kind,name,angle,variant,x,y,w,h,footX,footY,atlasX,atlasY\n");
        for (int k = 1; k <= n; k++)
        {
            if (bx1[k] < 0) continue; var o = objInfos[k - 1];
            string kindName = o.name.StartsWith("buildings") ? "building" : o.name.StartsWith("vegetation") ? "tree" : "object";
            sb.Append(k).Append(',').Append(kindName).Append(',').Append(o.name).Append(',').Append(o.angle).Append(',').Append(o.variant).Append(',')
              .Append(bx0[k]).Append(',').Append(by0[k]).Append(',').Append(bx1[k] - bx0[k] + 1).Append(',').Append(by1[k] - by0[k] + 1).Append(',')
              .Append(o.footX).Append(',').Append(o.footY).Append(',').Append(ax[k]).Append(',').Append(ay[k]).Append('\n');
        }
        Img.SaveText(System.IO.Path.Combine(dir, "layer_objects.csv"), sb.ToString());
    }

    public static void SaveCloudData(string dir)
    {
        var mask = new int[W * 2 * H * 2];
        for (int y = 0; y < H * 2; y++) for (int x = 0; x < W * 2; x++) { bool w = kind[(y / 2) * W + x / 2] == 1 && !stamped[(y / 2) * W + x / 2]; mask[y * W * 2 + x] = w ? unchecked((int)0xFFFFFFFF) : unchecked((int)0xFF000000); }
        Img.Save(System.IO.Path.Combine(dir, "lake_map_water_mask_1x.png"), W * 2, H * 2, mask);
        // tileable cloud field at native resolution, stepped into 3 levels (0 clear, 128 thin, 255 thick)
        const int T = 256;
        var tile = new int[T * 2 * T * 2];
        for (int y = 0; y < T; y++) for (int x = 0; x < T; x++)
        {
            // tileable fbm: sample a torus by wrapping the lattice
            double v = 0, amp = 0.5, n = 0; int per = 4;
            for (int o = 0; o < 4; o++) { v += TileNoise(x * per / (double)T, y * per / (double)T, per, 700 + o) * amp; n += amp; amp *= 0.5; per *= 2; }
            v /= n;
            int lvl = v > 0.62 ? 255 : v > 0.54 ? 128 : 0;
            int c = unchecked((int)0xFF000000) | (lvl << 16) | (lvl << 8) | lvl;
            tile[(y * 2) * T * 2 + x * 2] = c; tile[(y * 2) * T * 2 + x * 2 + 1] = c; tile[(y * 2 + 1) * T * 2 + x * 2] = c; tile[(y * 2 + 1) * T * 2 + x * 2 + 1] = c;
        }
        Img.Save(System.IO.Path.Combine(dir, "cloud_tile_512.png"), T * 2, T * 2, tile);
    }
    static double TileNoise(double x, double y, int per, int s)
    {
        int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y); double fx = Smooth(x - xi), fy = Smooth(y - yi);
        Func<int, int, double> hv = (a, b) => Hash(((a % per) + per) % per, ((b % per) + per) % per, s);
        double a00 = hv(xi, yi), a10 = hv(xi + 1, yi), a01 = hv(xi, yi + 1), a11 = hv(xi + 1, yi + 1);
        return a00 + (a10 - a00) * fx + (a01 - a00) * fy + (a00 - a10 - a01 + a11) * fx * fy;
    }
    static bool[] stamped = new bool[W * H];
    // ground darkened by an object's daylight drop shadow (sun from the upper left, shadow to the lower right)
    static bool[] sunShadow = new bool[W * H];
    // road pixels that are not path ground themselves: the worn 1px edge (PathEdges) and bridge decks (Put while roadPut)
    static bool[] roadEdge = new bool[W * H]; static bool roadPut;
    // The day map with every daylight drop shadow lifted: each shadowed ground pixel takes the colour of the nearest
    // unshadowed ground of the same kind. Used wherever the sun isn't the light: night, rain, and any pixel lit by a
    // window (a lamp can't leave the sun's shadow on the spot it lights).
    static int[] SunlessGround()
    {
        var o = (int[])px.Clone();
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int j = y * W + x; if (!sunShadow[j] || stamped[j]) continue;
            bool found = false;
            for (int r = 1; r <= 8 && !found; r++)
                for (int dy = -r; dy <= r && !found; dy++) for (int dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                    int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                    int n = ny * W + nx; if (sunShadow[n] || stamped[n] || kind[n] != kind[j]) continue;
                    o[j] = px[n]; found = true; break;
                }
        }
        return o;
    }
    static int[] sunless;
    static int ShadeOf(int c) { int best = c; double bd = 1e18; double l0 = R(c) * 0.3 + G(c) * 0.59 + B(c) * 0.11; foreach (var m in spriteColOrder) { double l = R(m) * 0.3 + G(m) * 0.59 + B(m) * 0.11; if (l >= l0 - 6) continue; double d = Dist2(m, Mul(c, 0.78)); if (d < bd) { bd = d; best = m; } } return best == c ? Nearest(Mul(c, 0.75)) : best; }
    static HashSet<int> spriteCols = new HashSet<int>();
    // the same colours in first-seen order: anything that loops over them must not depend on HashSet order (it differs
    // between .NET Framework and Unity's Mono, and ties pick the first match)
    static List<int> spriteColOrder = new List<int>();
    static void AddSpriteCol(int c) { if (spriteCols.Add(c)) spriteColOrder.Add(c); }
    static int Lift(int c, double k) { int r = Math.Min(255, (int)(R(c) * k)), g = Math.Min(255, (int)(G(c) * k)), b = Math.Min(255, (int)(B(c) * k)); return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b; }
    static HashSet<int> bldCols = new HashSet<int>(); static bool[] treeMask = new bool[W * H];
    // forest interiors read as shaded: the deeper a tree pixel is inside the canopy mass, the darker it gets
    public static double InnerShadeMax = 0.3;
    static void InnerShade()
    {
        var dist = new int[W * H]; const int INF = 9999;
        for (int i = 0; i < W * H; i++) dist[i] = treeMask[i] ? INF : 0;
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) { int i = y * W + x; if (dist[i] == 0) continue; int d = INF; if (x > 0) d = Math.Min(d, dist[i - 1] + 1); if (y > 0) d = Math.Min(d, dist[i - W] + 1); if (x > 0 && y > 0) d = Math.Min(d, dist[i - W - 1] + 1); if (x < W - 1 && y > 0) d = Math.Min(d, dist[i - W + 1] + 1); if (x == 0 || y == 0) d = Math.Min(d, 1); dist[i] = d; }
        for (int y = H - 1; y >= 0; y--) for (int x = W - 1; x >= 0; x--) { int i = y * W + x; if (dist[i] == 0) continue; int d = dist[i]; if (x < W - 1) d = Math.Min(d, dist[i + 1] + 1); if (y < H - 1) d = Math.Min(d, dist[i + W] + 1); if (x < W - 1 && y < H - 1) d = Math.Min(d, dist[i + W + 1] + 1); if (x > 0 && y < H - 1) d = Math.Min(d, dist[i + W - 1] + 1); dist[i] = d; }
        for (int i = 0; i < W * H; i++)
        {
            if (!treeMask[i] || dist[i] <= 2) continue;
            double k = 1 - Math.Min(InnerShadeMax, (dist[i] - 2) * 0.06); // fades in from 3 px inside the edge
            int c = Lift(px[i], k); px[i] = c; AddSpriteCol(c);
        }
    }
    static int[] owner = new int[W * H]; static int curOwner = 0; static double[] clumpBack = new double[1];
    // per-clump outline, 1px on the clump's own edge: where it meets empty ground, or a clump that sits behind it (higher on screen)
    static void OutlineClumps()
    {
        var src = (int[])px.Clone();
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int i = y * W + x, a = owner[i]; if (a <= 0) continue;
            bool edge = false, outer = false;
            int[] nb = { x > 0 ? i - 1 : -1, x < W - 1 ? i + 1 : -1, y > 0 ? i - W : -1, y < H - 1 ? i + W : -1 };
            foreach (int n in nb)
            {
                if (n < 0) continue; int b = owner[n];
                if (b == a) continue;
                if (b <= 0 && !stamped[n]) { edge = true; outer = true; break; } // open ground / water
                if (b > 0 && n == i - W && clumpBack[b] < clumpBack[a]) { edge = true; break; } // clump behind us, top edge only
            }
            if (edge) px[i] = outer ? Nearest(Mul(src[i], 0.4)) : ShadeOf(src[i]); // inner borders: just one shade darker
        }
    }
    static Dictionary<int, int> darkCache = new Dictionary<int, int>();
    static int Darker(int c) { int d; if (!darkCache.TryGetValue(c, out d)) { d = Nearest(Mul(c, 0.7)); darkCache[c] = d; } return d; }

    // ---------- fields ----------
    static readonly int[][] Fields = { new[]{ 236, 268, 262, 284 }, new[]{ 250, 236, 282, 252 }, new[]{ 560, 318, 596, 336 }, new[]{ 30, 150, 60, 170 }, new[]{ 600, 196, 630, 214 } }; // x0,y0,x1,y1
    static readonly int[][] FieldCols = { new[]{ C("#6b5a3a"), C("#857048") }, new[]{ C("#58603f"), C("#6c7449") }, new[]{ C("#7a6a45"), C("#958256") } };
    static bool InField(int x, int y) { return !RandomLayout && FieldId(x, y) >= 0; }
    static int FieldId(int x, int y) { for (int k = 0; k < Fields.Length; k++) { var f = Fields[k]; int skew = (y - f[1]) / 3; if (x >= f[0] + skew && x <= f[2] + skew && y >= f[1] && y <= f[3]) return k; } return -1; }

    // ---------- pixel rules: one fixed palette, no stray single pixels ----------
    static List<int> master;
    static void BuildMaster()
    {
        master = new List<int>();
        Action<int[]> add = a => { foreach (var c in a) if (!master.Contains(c)) master.Add(c); };
        add(Water); add(Ground); add(Grass); add(PathC); add(Stone); add(Roof); add(Wall);
        foreach (var t in Trees) add(t);
        foreach (var f in FieldCols) add(f);
        add(new[]{ Mud, Bank, Sand, Sand2, C("#3d382e"), C("#55503f"), C("#a7b0bd"), C("#8d98a6"), C("#2c2a2a"), C("#3a2a22"), C("#2f3540"), C("#5a3a26"), C("#3b271b"), C("#c9c4b6"), C("#2c3a35"), C("#393b30"), C("#45473a") });
    }
    static int Nearest(int c)
    {
        int best = master[0]; double bd = 1e18;
        foreach (var m in master)
        {
            double dr = R(c) - R(m), dg = G(c) - G(m), db = B(c) - B(m);
            double d = dr * dr * 0.3 + dg * dg * 0.59 + db * db * 0.11;
            if (d < bd) { bd = d; best = m; }
        }
        return best;
    }
    static void Quantize() { var cache = new Dictionary<int, int>(); for (int i = 0; i < px.Length; i++) { int c = px[i], q; if (!cache.TryGetValue(c, out q)) { q = Nearest(c); cache[c] = q; } px[i] = q; } }
    static void CleanOrphans()
    {
        var src = (int[])px.Clone();
        for (int y = 1; y < H - 1; y++) for (int x = 1; x < W - 1; x++)
        {
            int c = src[y * W + x], same = 0; var cnt = new Dictionary<int, int>();
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue; int n = src[(y + dy) * W + x + dx];
                if (n == c) same++; int v; cnt.TryGetValue(n, out v); cnt[n] = v + 1;
            }
            if (same == 0) { int bestC = c, bestN = 0; foreach (var kv in cnt) if (kv.Value > bestN) { bestN = kv.Value; bestC = kv.Key; } px[y * W + x] = bestC; }
        }
    }
    public static int ColorCount() { var s = new HashSet<int>(px); return s.Count; }

    public static int MaxClump = 10;
    // clump species: 0 dark green, 1 teal, 2 gold, 3 ochre. Autumn clumps are whole clumps, not scattered single trees.
    static double ClumpSpecies(double x, double y)
    {
        double n = Fbm(x * 0.016, y * 0.016, 51, 3), m = Fbm(x * 0.05, y * 0.05, 52, 2), r = Hash((int)x, (int)y, 54);
        if (n > 0.6 || r < 0.12) return r < 0.06 ? 3 : 2;
        return m > 0.52 ? 1 : 0;
    }
    static double LoneSpecies(double x, double y) { double r = Hash((int)x, (int)y, 55); return r < 0.25 ? 2 : (r < 0.4 ? 3 : (r < 0.7 ? 0 : 1)); }
    static string SpeciesName(double sp, int x, int y)
    {
        double r = Hash(x, y, 56);
        if (r < 0.012) return "vegetation/dead_tree";
        int s = (int)sp;
        if (r > 0.9) s = s >= 2 ? (s == 2 ? 3 : 2) : (s == 0 ? 1 : 0); // a little variety inside a clump, same family
        return s == 0 ? "vegetation/tree_dark_green" : s == 1 ? "vegetation/tree_teal" : s == 2 ? "vegetation/tree_gold" : "vegetation/tree_small_ochre";
    }
    // whole image to one palette of n real colours (k-means on the colours used, centres snapped to existing colours)
    // terrain 24 colours, trees 36 colours; building colours are kept as drawn (walls/roofs must not drift into tree colours)
    static void ReducePalette(int n) { ReduceSet(14, 0); ReduceSet(28, 1); ReduceSet(8, 2); } // buildings get their own small set, so walls never become tree colours
    static void ReduceSet(int n, int set)
    {
        var count = new Dictionary<int, int>(); foreach (var c in px) { int v; count.TryGetValue(c, out v); count[c] = v + 1; }
        var cols = new List<int>();
        foreach (var k in count.Keys)
        {
            int s = bldCols.Contains(k) ? 2 : (spriteCols.Contains(k) ? 1 : 0);
            if (s == set) cols.Add(k);
        }
        if (cols.Count <= n) return;
        SortNetFx(cols, (a, b) => count[b].CompareTo(count[a]));
        var cent = new List<int> { cols[0] };
        while (cent.Count < n) // farthest-point init weighted by frequency
        {
            int best = cols[0]; double bd = -1;
            foreach (var c in cols) { double d = 1e18; foreach (var m in cent) d = Math.Min(d, Dist2(c, m)); d *= Math.Sqrt(count[c]); if (d > bd) { bd = d; best = c; } }
            cent.Add(best);
        }
        var assign = new Dictionary<int, int>();
        for (int it = 0; it < 8; it++)
        {
            var sr = new double[n]; var sg = new double[n]; var sb = new double[n]; var sw = new double[n];
            foreach (var c in cols) { int bi = 0; double bd = 1e18; for (int k = 0; k < n; k++) { double d = Dist2(c, cent[k]); if (d < bd) { bd = d; bi = k; } } assign[c] = bi; double w = count[c]; sr[bi] += R(c) * w; sg[bi] += G(c) * w; sb[bi] += B(c) * w; sw[bi] += w; }
            for (int k = 0; k < n; k++)
            {
                if (sw[k] == 0) continue;
                int mean = unchecked((int)0xFF000000) | ((int)(sr[k] / sw[k]) << 16) | ((int)(sg[k] / sw[k]) << 8) | (int)(sb[k] / sw[k]);
                int snap = cent[k]; double bd = 1e18; foreach (var c in cols) if (assign[c] == k) { double d = Dist2(c, mean); if (d < bd) { bd = d; snap = c; } }
                cent[k] = snap;
            }
        }
        for (int i = 0; i < px.Length; i++) { int c = px[i]; int a; if (assign.TryGetValue(c, out a)) px[i] = cent[a]; }
    }
    // camera focus: centre stays sharp, the outside gets progressively blurrier (box blur radius 1..3 by distance).
    // Blurred colours are snapped back to the image's own palette, so the colour count does not grow.
    public static double TiltBand = 0.2; public static bool Focus = false; public static double FocusRx = 0.44, FocusRy = 0.42, FocusCx = 0.5, FocusCy = 0.48;
    static void FocusBlur()
    {
        var pal = new List<int>(); { var seen = new HashSet<int>(); foreach (var c0 in px) if (seen.Add(c0)) pal.Add(c0); } var snap = new Dictionary<int, int>();
        Func<int, int> toPal = c => { int q; if (snap.TryGetValue(c, out q)) return q; int best = pal[0]; double bd = 1e18; foreach (var m in pal) { double d = Dist2(c, m); if (d < bd) { bd = d; best = m; } } snap[c] = best; return best; };
        var src = (int[])px.Clone();
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            double d = Math.Abs(y / (double)H - FocusCy) / TiltBand; // tilt-shift: only the vertical distance from the sharp band counts
            if (d < 1.0) continue;
            double sigma = Math.Min(2.6, (d - 1.0) * 1.6); if (sigma < 0.35) continue; // grows smoothly toward top and bottom
            int r = (int)Math.Ceiling(sigma * 2);
            double sr = 0, sg = 0, sb = 0, n = 0;
            for (int oy = -r; oy <= r; oy++) for (int ox = -r; ox <= r; ox++)
            {
                int xx = Math.Max(0, Math.Min(W - 1, x + ox)), yy = Math.Max(0, Math.Min(H - 1, y + oy)); int c = src[yy * W + xx];
                double w = DExp(-(ox * ox + oy * oy) / (2 * sigma * sigma));
                sr += R(c) * w; sg += G(c) * w; sb += B(c) * w; n += w;
            }
            int avg = unchecked((int)0xFF000000) | ((int)(sr / n) << 16) | ((int)(sg / n) << 8) | (int)(sb / n);
            px[y * W + x] = toPal(avg);
        }
    }
    // ---------- tone match to the game's current background (Reinhard transfer in Lab, per area) ----------
    public static string ToneRef = null; public static double ToneStrength = 0.85, ToneChroma = 0.9;
    static void Lab(int c, out double L, out double A, out double Bb)
    {
        Func<double, double> lin = v => { v /= 255.0; return v <= 0.04045 ? v / 12.92 : DPow((v + 0.055) / 1.055, 2.4); };
        double r = lin(R(c)), g = lin(G(c)), b = lin(B(c));
        double X = (r * 0.4124 + g * 0.3576 + b * 0.1805) / 0.95047, Y = r * 0.2126 + g * 0.7152 + b * 0.0722, Z = (r * 0.0193 + g * 0.1192 + b * 0.9505) / 1.08883;
        Func<double, double> f = t => t > 0.008856 ? DPow(t, 1 / 3.0) : 7.787 * t + 16 / 116.0;
        double fx = f(X), fy = f(Y), fz = f(Z); L = 116 * fy - 16; A = 500 * (fx - fy); Bb = 200 * (fy - fz);
    }
    static int FromLab(double L, double A, double Bb)
    {
        double fy = (L + 16) / 116, fx = fy + A / 500, fz = fy - Bb / 200;
        Func<double, double> fi = t => t * t * t > 0.008856 ? t * t * t : (t - 16 / 116.0) / 7.787;
        double X = fi(fx) * 0.95047, Y = fi(fy), Z = fi(fz) * 1.08883;
        double r = X * 3.2406 - Y * 1.5372 - Z * 0.4986, g = -X * 0.9689 + Y * 1.8758 + Z * 0.0415, b = X * 0.0557 - Y * 0.2040 + Z * 1.0570;
        Func<double, int> gam = v => { v = v <= 0.0031308 ? 12.92 * v : 1.055 * DPow(Math.Max(0, v), 1 / 2.4) - 0.055; return Math.Max(0, Math.Min(255, (int)NetRound(v * 255))); };
        return unchecked((int)0xFF000000) | (gam(r) << 16) | (gam(g) << 8) | gam(b);
    }
    // reference classes by hue in the old background: 0 water (cyan/blue), 1 foliage (greens), 2 stone/ground (purples, greys)
    static int RefClass(int c)
    {
        double r = R(c) / 255.0, g = G(c) / 255.0, b = B(c) / 255.0, mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)), d = mx - mn;
        double s = mx > 0 ? d / mx : 0, h = 0;
        if (d > 0) { if (mx == r) h = 60 * (((g - b) / d) % 6); else if (mx == g) h = 60 * ((b - r) / d + 2); else h = 60 * ((r - g) / d + 4); }
        if (h < 0) h += 360;
        if (s > 0.25 && h >= 165 && h <= 215) return 0;
        if (s > 0.2 && h >= 60 && h < 165) return 1;
        return 2;
    }
    static void ToneMatch()
    {
        if (string.IsNullOrEmpty(ToneRef)) return;
        var st = new double[3, 6]; var cnt = new double[3];
        int rw, rh; var refPx = Img.Load(ToneRef, out rw, out rh);
            for (int y = 0; y < rh; y += 2) for (int x = 0; x < rw; x += 2)
            {
                int c = refPx[y * rw + x]; int k = RefClass(c); double L, A, Bb; Lab(c, out L, out A, out Bb);
                st[k, 0] += L; st[k, 1] += A; st[k, 2] += Bb; st[k, 3] += L * L; st[k, 4] += A * A; st[k, 5] += Bb * Bb; cnt[k]++;
            }
        var refM = new double[3, 3]; var refS = new double[3, 3];
        for (int k = 0; k < 3; k++) for (int j = 0; j < 3; j++) { double m = st[k, j] / Math.Max(1, cnt[k]); refM[k, j] = m; refS[k, j] = Math.Sqrt(Math.Max(1e-6, st[k, j + 3] / Math.Max(1, cnt[k]) - m * m)); }
        // source classes in the new map: 0 water, 1 trees, 2 ground/plaza/paths; buildings untouched
        Func<int, int> cls = i => bldPix(i) ? -1 : kind[i] == 1 && !stamped[i] ? 0 : treeMask[i] ? 1 : 2;
        var sm = new double[3, 6]; var sc = new double[3];
        for (int i = 0; i < px.Length; i++) { int k = cls(i); if (k < 0) continue; double L, A, Bb; Lab(px[i], out L, out A, out Bb); sm[k, 0] += L; sm[k, 1] += A; sm[k, 2] += Bb; sm[k, 3] += L * L; sm[k, 4] += A * A; sm[k, 5] += Bb * Bb; sc[k]++; }
        var srcM = new double[3, 3]; var srcS = new double[3, 3];
        for (int k = 0; k < 3; k++) for (int j = 0; j < 3; j++) { double m = sm[k, j] / Math.Max(1, sc[k]); srcM[k, j] = m; srcS[k, j] = Math.Sqrt(Math.Max(1e-6, sm[k, j + 3] / Math.Max(1, sc[k]) - m * m)); }
        var cache = new Dictionary<long, int>();
        for (int i = 0; i < px.Length; i++)
        {
            int k = cls(i); if (k < 0) continue; int c = px[i]; long key = ((long)k << 32) | (uint)c; int o;
            if (!cache.TryGetValue(key, out o))
            {
                double L, A, Bb; Lab(c, out L, out A, out Bb);
                double L2 = (L - srcM[k, 0]) * Math.Min(1.4, refS[k, 0] / srcS[k, 0]) + refM[k, 0];
                double A2 = ((A - srcM[k, 1]) * Math.Min(1.6, refS[k, 1] / srcS[k, 1]) + refM[k, 1]) * ToneChroma;
                double B2 = ((Bb - srcM[k, 2]) * Math.Min(1.6, refS[k, 2] / srcS[k, 2]) + refM[k, 2]) * ToneChroma;
                L2 = L + (L2 - L) * ToneStrength; A2 = A + (A2 - A) * ToneStrength; B2 = Bb + (B2 - Bb) * ToneStrength;
                o = FromLab(L2, A2, B2); cache[key] = o;
            }
            px[i] = o; if (k == 1) AddSpriteCol(o);
        }
    }
    // ---------- window lights (for night / dark rain): a separate overlay layer the game can fade in ----------
    static List<int> windows = new List<int>(); static List<int> windowAng = new List<int>(); static List<int> windowObj = new List<int>();
    static readonly int WindowCol = unchecked((int)0xFF302E29); // the pack's window/door colour
    // Light follows the direction the windows face: a cone thrown onto the ground in front of the wall,
    // fading with distance; the building behind the window gets only a 1px glow. Intensity is stepped (pixel art).
    public static double LightLen = 13, LightSpread = 0.55;
    // ---- light sources and what blocks them (shared by the bake below and by live lights in a game engine) ----
    // emitter: { kind, x, y, a, dirx, diry, strength, rx0, ry0, rx1, ry1, owner }   (native map px)
    //   kind 0 = a window or door the camera sees: (x, y) is the window pixel, a its facing angle (pack angle, degrees)
    //   kind 1 = a window on a hidden wall (side or back): light leaves (x, y) along (dirx, diry) at `strength`;
    //            rx0..ry1 is its building's box, which gets none of it. owner = object id (draw order) of the building.
    //   A window pixel that an object drawn later covers (a tree or another house in front) gives no light: includeCovered
    //   = false drops it (the bake); true keeps it for engines, where it lights up again once the cover moves away.
    public static List<double[]> LightEmitters(bool includeCovered)
    {
        var list = new List<double[]>();
        for (int n = 0; n < windows.Count; n++)
        {
            if (!includeCovered && objId[windows[n]] != windowObj[n]) continue;
            list.Add(new double[]{ 0, windows[n] % W, windows[n] / W, windowAng[n], 0, 0, 0, 0, 0, 0, 0, windowObj[n] });
        }
        // windows / doors on the other walls (left, right, back): not visible from this camera, but their light
        // falls on the ground beside and behind the building. Each wall gets one with some probability.
        foreach (var r in bRects)
        {
            int bx0 = r[0], by0 = r[1], bx1 = r[2], by1 = r[3], seed = r[4], owner = r[5];
            int midY = (by0 + by1) / 2 + 1, midX = (bx0 + bx1) / 2;
            if (Hash(seed, 1, 301) < 0.75) list.Add(new double[]{ 1, bx0 - 1, midY, 0, -1, 0.15, 0.75, bx0, by0, bx1, by1, owner });
            if (Hash(seed, 2, 302) < 0.75) list.Add(new double[]{ 1, bx1 + 1, midY, 0, 1, 0.15, 0.75, bx0, by0, bx1, by1, owner });
            if (Hash(seed, 3, 303) < 0.6) list.Add(new double[]{ 1, midX, by0 - 1, 0, 0, -1, 0.55, bx0, by0, bx1, by1, owner });
        }
        return list;
    }
    // occluder grid: 1 = tree pixel, 2 = building pixel (blocks light; right in front of a window it is that window's own wall)
    public static byte[] LightOccluders()
    {
        var occ = new byte[W * H];
        for (int i = 0; i < W * H; i++) if (stamped[i]) occ[i] = treeMask[i] ? (byte)1 : bldCols.Contains(px[i]) ? (byte)2 : (byte)0;
        return occ;
    }
    // The light map: per pixel 0..1, stepped into a few bands (pixel art). Pure function: everything comes in as arguments.
    public static double[] ComputeLightMap(int w, int h, List<double[]> emitters, byte[] occ)
    {
        var I = new double[w * h];
        foreach (var e in emitters)
        {
            if (e[0] < 0.5)
            {
                int x0 = (int)e[1], y0 = (int)e[2], ang = (int)e[3]; if (x0 < 0 || y0 < 0 || x0 >= w || y0 >= h) continue; int i0 = y0 * w + x0;
                // facing on screen: front (0) = down; +45 = down-right; 315 = down-left; 90/270 = sideways; 135..225 = away (little light)
                double rad = ang * Math.PI / 180.0; double fx = DSin(rad), fy = DCos(rad);
                double strength = fy < -0.2 ? 0.35 : 1.0; // windows facing away from the camera spill little visible light
                if (fy < 0) fy = 0.25;                     // still cast toward the viewer side a bit
                double len = Math.Sqrt(fx * fx + fy * fy); fx /= len; fy /= len;
                I[i0] = Math.Max(I[i0], 1.0);
                int R0 = (int)LightLen + 2;
                for (int dy = -2; dy <= R0; dy++) for (int dx = -R0; dx <= R0; dx++)
                {
                    int x = x0 + dx, y = y0 + dy; if (x < 0 || y < 0 || x >= w || y >= h) continue; int j = y * w + x;
                    double along = dx * fx + dy * fy, lat = Math.Abs(dx * fy - dy * fx), v;
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) <= 1) v = 0.6;                       // glow right around the window
                    else if (along <= 0) continue;                                                 // nothing behind the wall
                    else
                    {
                        double half = 1.0 + along * LightSpread; if (lat > half + 0.5) continue;
                        v = (1 - along / LightLen) * (lat > half - 0.5 ? 0.6 : 1.0);
                        if (v <= 0) continue;
                        if (occ[j] == 2 && along < 3) v *= 0.3;                                    // its own wall
                    }
                    v *= strength;
                    if (along > 1 && OccludedIn(occ, w, h, x0, y0, x, y, 3)) v = 0;   // something stands between the window and this pixel
                    I[j] = Math.Max(I[j], v); // brightest source wins (no blown-out sums)
                }
            }
            else
            {
                int ex = (int)e[1], ey = (int)e[2]; double bx0 = e[7], by0 = e[8], bx1 = e[9], by1 = e[10];
                double fx = e[4], fy = e[5], l = Math.Sqrt(fx * fx + fy * fy); fx /= l; fy /= l; double len = LightLen * 0.8;
                int R0 = (int)len + 2;
                for (int dy = -R0; dy <= R0; dy++) for (int dx = -R0; dx <= R0; dx++)
                {
                    int x = ex + dx, y = ey + dy; if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    if (x >= bx0 && x <= bx1 && y >= by0 && y <= by1) continue;            // not on its own building
                    double along = dx * fx + dy * fy, lat = Math.Abs(dx * fy - dy * fx); if (along <= 0) continue;
                    double half = 1.0 + along * LightSpread; if (lat > half + 0.5) continue;
                    double v = (1 - along / len) * (lat > half - 0.5 ? 0.6 : 1.0) * e[6]; if (v <= 0) continue;
                    if (OccludedIn(occ, w, h, ex, ey, x, y, 1)) continue;
                    int j = y * w + x; I[j] = Math.Max(I[j], v);
                }
            }
        }
        // step the intensity into a few bands
        for (int j = 0; j < I.Length; j++) { double v = I[j]; I[j] = v >= 0.95 ? 1.0 : v >= 0.6 ? 0.62 : v >= 0.38 ? 0.4 : v >= 0.18 ? 0.22 : v >= 0.07 ? 0.1 : 0; }
        return I;
    }

    public static void SaveLights(string dir)
    {
        sunless = SunlessGround();
        var I = ComputeLightMap(W, H, LightEmitters(false), LightOccluders());
        lightI = I;
        int warm = C("#ffc070");
        // export: light map for an additive layer in the game (RGB = warm light, A = intensity)
        var lights = new int[W * 2 * H * 2];
        for (int y = 0; y < H * 2; y++) for (int x = 0; x < W * 2; x++) { double v = I[(y / 2) * W + x / 2]; lights[y * W * 2 + x] = ((int)(v * 255) << 24) | (warm & 0xFFFFFF); }
        Img.Save(System.IO.Path.Combine(dir, "lake_map_lights_1x.png"), W * 2, H * 2, lights);
        // previews: the map darkened, then lit by the light map (surfaces keep their own texture, tinted warm)
        foreach (var mode in new[] { "rain", "night" })
        {
            double dark = mode == "rain" ? 0.42 : 0.62; int tint = mode == "rain" ? C("#1e2836") : C("#0d1222"); double li = mode == "rain" ? 0.85 : 1.0;
            var outPx = new int[W * H];
            for (int j = 0; j < W * H; j++)
            {
                int c0 = sunless[j]; int c = Mix(c0, tint, dark); double v = I[j] * li;   // rain / night: no sun, so no sun shadows
                if (v > 0)
                {
                    if (v >= 0.99) c = C("#ffe39a"); // the lit window itself
                    else
                    {
                        // light the ORIGINAL surface colour back up, warm-tinted, in proportion to the intensity
                        double k = Math.Min(1, v * 1.25);
                        int lit = unchecked((int)0xFF000000) | (Math.Min(255, (int)(R(c0) * 1.15 + 24)) << 16) | (Math.Min(255, (int)(G(c0) * 0.98 + 10)) << 8) | Math.Min(255, (int)(B(c0) * 0.62));
                        c = Mix(c, lit, k);
                    }
                }
                outPx[j] = c;
            }
            var keep = px; px = outPx; Save(System.IO.Path.Combine(dir, "lake_map_" + mode + "_preview_1x.png"), 2); px = keep;
        }
    }
    // Light stops at objects: march from the light source to the target pixel; if a tree or another building pixel
    // lies strictly between them, the target is in shadow. The blocking object itself still gets lit on its facing side.
    // skipNear: first pixels next to the source belong to its own wall and never block.
    static bool OccludedIn(byte[] occ, int w, int h, int x0, int y0, int x1, int y1, int skipNear)
    {
        int dx = x1 - x0, dy = y1 - y0, n = Math.Max(Math.Abs(dx), Math.Abs(dy)); if (n <= 1) return false;
        for (int k = skipNear; k < n; k++)
        {
            int x = x0 + (int)NetRound(dx * k / (double)n), y = y0 + (int)NetRound(dy * k / (double)n);
            if (x < 0 || y < 0 || x >= w || y >= h) return false;
            if (x == x1 && y == y1) return false;
            byte o = occ[y * w + x]; if (o == 0) continue;
            if (o == 1) return true;                              // a tree crown in the way
            if (k > skipNear + 1) return true;                    // another building (or the far side of this one)
        }
        return false;
    }
    // ---------- condition shots: time of day x weather, with lights and a cloud-shadow snapshot ----------
    static double[] lightI;
    public static void SaveConditions(string dir)
    {
        const int T = 256; var cl = new int[T * T];
        for (int y = 0; y < T; y++) for (int x = 0; x < T; x++)
        {
            double v = 0, amp = 0.5, n = 0; int per = 4;
            for (int o = 0; o < 4; o++) { v += TileNoise(x * per / (double)T, y * per / (double)T, per, 700 + o) * amp; n += amp; amp *= 0.5; per *= 2; }
            v /= n; cl[y * T + x] = v > 0.62 ? 2 : v > 0.54 ? 1 : 0;
        }
        if (sunless == null) sunless = SunlessGround();
        string[] times = { "morning", "day", "dusk", "night" }; string[] weathers = { "sunny", "cloudy", "rain", "mist" };
        // time: tint colour, tint amount, darkness, light strength
        int[] tTint = { C("#ffd2a0"), C("#ffffff"), C("#ff8048"), C("#0d1222") };
        double[] tAmt = { 0.1, 0.0, 0.2, 0.0 }, tDark = { 0.0, 0.0, 0.18, 0.62 }, tLight = { 0.0, 0.0, 0.55, 1.0 };
        int shotW = W, shotH = H; var grid = new int[shotW * 4 * shotH * 4];
        for (int ti = 0; ti < 4; ti++) for (int wi = 0; wi < 4; wi++)
        {
            string wth = weathers[wi]; var o = new int[W * H];
            double desat = wth == "cloudy" ? 0.3 : wth == "rain" ? 0.4 : wth == "mist" ? 0.35 : 0;
            double wDark = wth == "cloudy" ? 0.12 : wth == "rain" ? 0.3 : wth == "mist" ? 0.08 : 0;
            double light = Math.Min(1, tLight[ti] + (wth == "rain" ? 0.45 : wth == "mist" ? 0.25 : wth == "cloudy" ? 0.15 : 0));
            if (ti == 1 && wth != "rain") light = 0; // no lights in clear-ish daytime
            double shadowCover = wth == "sunny" ? 1 : wth == "cloudy" ? 2 : 0; // which cloud levels cast shadows (rain/mist: diffuse, none)
            int ox = 37 * (ti * 4 + wi), oy = 19 * (ti * 4 + wi); // different cloud position per shot
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int j = y * W + x;
                double v = lightI != null ? lightI[j] * light : 0;
                // daylight drop shadows only where the sun is the light: not at night, not under rain, not under a lamp
                int c = (ti == 3 || wth == "rain" || v > 0) ? sunless[j] : px[j];
                bool water = kind[j] == 1 && !stamped[j]; int lv = cl[((y + oy) % T) * T + ((x + ox) % T)];
                if (shadowCover > 0 && !water && lv >= (shadowCover == 1 ? 2 : 1)) c = Lift(c, lv == 2 ? 0.8 : 0.88);
                if (water && lv > 0 && wth != "rain") c = Mix(c, C("#8a96a8"), lv == 2 ? 0.22 : 0.12);
                if (desat > 0) { int l = (R(c) * 30 + G(c) * 59 + B(c) * 11) / 100; c = Mix(c, unchecked((int)0xFF000000) | (l << 16) | (l << 8) | l, desat); }
                if (tAmt[ti] > 0) c = Mix(c, tTint[ti], tAmt[ti]);
                double dark = Math.Min(0.8, tDark[ti] + wDark); if (dark > 0) c = Mix(c, ti == 3 ? tTint[3] : C("#1e2836"), dark);
                if (wth == "mist") { int band = Math.Min(3, (H - y) / (H / 4)); c = Mix(c, ti == 3 ? C("#2a3242") : C("#a3abb5"), 0.12 + band * 0.08); }
                if (v > 0)
                {
                    int c0 = sunless[j];
                    if (lightI[j] >= 0.99 && light > 0.3) c = C("#ffe39a");
                    else { int lit = unchecked((int)0xFF000000) | (Math.Min(255, (int)(R(c0) * 1.15 + 24)) << 16) | (Math.Min(255, (int)(G(c0) * 0.98 + 10)) << 8) | Math.Min(255, (int)(B(c0) * 0.62)); c = Mix(c, lit, Math.Min(1, v * 1.25)); }
                }
                if (wth == "rain" && Hash(x, y / 3, 811) < 0.01) c = Mix(c, C("#a9b7cc"), 0.45); // 1px rain streaks (3 rows)
                o[j] = c;
            }
            var keep = px; px = o; Save(System.IO.Path.Combine(dir, "cond_" + times[ti] + "_" + wth + ".png"), 1); px = keep;
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) grid[(ti * shotH + y) * (shotW * 4) + wi * shotW + x] = o[y * W + x];
        }
        Img.Save(System.IO.Path.Combine(dir, "cond_grid.png"), shotW * 4, shotH * 4, grid);
    }
    static bool bldPix(int i) { return stamped[i] && !treeMask[i] && bldCols.Contains(px[i]); }
    static double Dist2(int a, int b) { double dr = R(a) - R(b), dg = G(a) - G(b), db = B(a) - B(b); return dr * dr * 0.3 + dg * dg * 0.59 + db * db * 0.11; }
    // variants come in patches (low-frequency noise) so neighbouring trees share a shade, with a little per-tree jitter
    static int TreeVariant(string nm, double x, double y)
    {
        double n = Fbm(x * 0.03 + 7, y * 0.03, 61, 2), r = Hash((int)x, (int)y, 62);
        if (nm.Contains("gold") || nm.Contains("ochre"))
        {
            if (n > 0.58) return r < 0.7 ? 4 : 5;   // orange patches with some rust
            if (n < 0.4) return r < 0.5 ? 5 : 0;    // rust-brown patches
            return r < 0.25 ? 4 : 0;
        }
        if (nm.Contains("dead")) return 0;
        if (n > 0.6) return r < 0.6 ? 1 : 6;        // lighter / olive groves
        if (n < 0.4) return r < 0.6 ? 2 : 3;        // darker / cooler groves
        return r < 0.15 ? 6 : (r > 0.88 ? 2 : 0);
    }
    static string TreeSprite(double x, double y)
    {
        double n = Fbm(x * 0.016, y * 0.016, 51, 3), m = Fbm(x * 0.05, y * 0.05, 52, 2), r = Hash((int)x, (int)y, 53);
        if (r < 0.015) return "vegetation/dead_tree";
        if (n > 0.64) return "vegetation/tree_gold";
        if (n > 0.59) return r < 0.5 ? "vegetation/tree_small_ochre" : "vegetation/tree_gold";
        if (r < 0.06) return "vegetation/tree_small_ochre";
        return m > 0.55 ? "vegetation/tree_teal" : "vegetation/tree_dark_green";
    }
    // world px (the map is still 2x here): 1 native dot = 2x2 world px
    public static int MinIslandArea = 900;   // land bodies smaller than this become water (900 world px ~ 15x15 native)
    public static int MinPondArea = 400;     // water bodies smaller than this become land
    public static int MinLandWidth = 6;      // land narrower than this (world px) between two waters is removed
    static void RemoveSpecks()
    {
        // thin slivers first: a land pixel with water within MinLandWidth/2 on opposite sides (horizontal or vertical)
        int hw = MinLandWidth / 2; var thin = new List<int>();
        for (int y = hw; y < H - hw; y++) for (int x = hw; x < W - hw; x++)
        {
            int i = y * W + x; if (kind[i] == 1 || kind[i] == 2) continue;
            bool l = false, r = false, u = false, d = false;
            for (int k = 1; k <= hw; k++) { if (kind[i - k] == 1) l = true; if (kind[i + k] == 1) r = true; if (kind[i - k * W] == 1) u = true; if (kind[i + k * W] == 1) d = true; }
            if ((l && r) || (u && d)) thin.Add(i);
        }
        foreach (int i in thin) kind[i] = 1;
        // then small bodies, both ways
        FillSmall(false, MinIslandArea, 1);
        FillSmall(true, MinPondArea, 0);
    }
    // flood-fill components of water (water=true) or land (water=false); components smaller than minArea become the other kind
    static void FillSmall(bool water, int minArea, byte to)
    {
        var seen = new bool[W * H]; var stack = new Stack<int>(); var comp = new List<int>();
        for (int s = 0; s < W * H; s++)
        {
            if (seen[s] || ((kind[s] == 1) != water)) continue;
            comp.Clear(); stack.Push(s); seen[s] = true; bool edge = false, plaza = false;
            while (stack.Count > 0)
            {
                int j = stack.Pop(); comp.Add(j); int x = j % W, y = j / W; if (kind[j] == 2) plaza = true;
                if (x == 0 || y == 0 || x == W - 1 || y == H - 1) edge = true;
                if (x > 0 && !seen[j - 1] && ((kind[j - 1] == 1) == water)) { seen[j - 1] = true; stack.Push(j - 1); }
                if (x < W - 1 && !seen[j + 1] && ((kind[j + 1] == 1) == water)) { seen[j + 1] = true; stack.Push(j + 1); }
                if (y > 0 && !seen[j - W] && ((kind[j - W] == 1) == water)) { seen[j - W] = true; stack.Push(j - W); }
                if (y < H - 1 && !seen[j + W] && ((kind[j + W] == 1) == water)) { seen[j + W] = true; stack.Push(j + W); }
            }
            // bodies cut by the canvas edge continue off-map, and the board plaza must stay: keep those
            if (edge || plaza || comp.Count >= minArea) continue;
            foreach (int j in comp) kind[j] = to;
        }
    }
    static double TreeR(double x, double y) { return 3.0 + Hash((int)(x * 7), (int)(y * 7), 2) * 2.6 + (Fbm(x * 0.02, y * 0.02, 22, 2) - 0.5) * 2; }

    static int[] Species(double x, double y)
    {
        double n = Fbm(x * 0.016, y * 0.016, 51, 3), m = Fbm(x * 0.05, y * 0.05, 52, 2), r = Hash((int)x, (int)y, 53);
        int s;
        if (n > 0.6) s = 3; else if (n > 0.53) s = 2; else if (n > 0.49 && m > 0.5) s = 4; else s = m > 0.55 ? 1 : 0;
        if (r < 0.08) s = 2 + (int)(r * 37) % 3; else if (r > 0.94) s = 0;
        return Trees[s];
    }

    static void Put(int x, int y, int c) { x = (x + OX) / 2; y = (y + OY) / 2; if (x >= 0 && y >= 0 && x < W && y < H) { px[y * W + x] = c; if (downsampled) stamped[y * W + x] = true; roadEdge[y * W + x] = roadPut; } }   // court and boat pixels cover any road under them

    static bool Land(int i) { return kind[i] != 1; }
    // rule: where two different ground colours meet, interlock 2x2 pixel clumps instead of a straight cut
    static void BlendEdges()
    {
        var src = (int[])px.Clone();
        for (int y = 0; y < H - 1; y++) for (int x = 0; x < W - 1; x++)
        {
            int i = y * W + x; if (!Land(i) || kind[i] == 3 || kind[i] == 2) continue;
            int r = i + 1, d = i + W;
            bool okR = Land(r) && kind[r] != 3 && kind[r] != 2 && src[r] != src[i];
            bool okD = Land(d) && kind[d] != 3 && kind[d] != 2 && src[d] != src[i];
            if (wdist[i] < 2.5) continue; // keep the shore bands crisp
            if (okR && Hash(x >> 1, y >> 1, 401) < 0.4) px[i] = src[r];
            else if (okD && Hash(x >> 1, y >> 1, 402) < 0.4) px[i] = src[d];
        }
    }
    // rule: paths are clearly separated from the ground: 1px worn edge, darker on the lower/right side
    static void PathEdges()
    {
        var src = (int[])px.Clone();
        for (int y = 1; y < H - 1; y++) for (int x = 1; x < W - 1; x++)
        {
            int i = y * W + x; if (kind[i] != 3) continue;
            int[] nb = { i + W, i + 1, i - W, i - 1 };
            for (int k = 0; k < 4; k++) { int n = nb[k]; if (kind[n] == 3 || kind[n] == 1 || kind[n] == 2) continue; px[n] = k < 2 ? Ground[0] : Ground[1]; roadEdge[n] = true; }
        }
    }
    // rule: a clump of objects (trees, buildings) gets one dark outline around the clump, none inside it
    static void OutlineClusters(int minArea)
    {
        var comp = new int[W * H]; int id = 0; var area = new List<int> { 0 };
        var stack = new Stack<int>();
        for (int i = 0; i < W * H; i++)
        {
            if (!stamped[i] || comp[i] != 0) continue;
            id++; int a = 0; stack.Push(i); comp[i] = id;
            while (stack.Count > 0)
            {
                int j = stack.Pop(); a++; int jx = j % W, jy = j / W;
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = jx + dx, ny = jy + dy; if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                    int n = ny * W + nx; if (stamped[n] && comp[n] == 0) { comp[n] = id; stack.Push(n); }
                }
            }
            area.Add(a);
        }
        var src = (int[])px.Clone();
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int i = y * W + x; if (stamped[i]) continue;
            int[] nb = { x > 0 ? i - 1 : -1, x < W - 1 ? i + 1 : -1, y > 0 ? i - W : -1, y < H - 1 ? i + W : -1 };
            foreach (int n in nb)
            {
                if (n < 0 || !stamped[n] || owner[n] > 0) continue;
                if (area[comp[n]] < minArea && !treeMask[n]) continue; // trees get an outline even when standing alone
                px[i] = Nearest(Mul(src[n], 0.42)); objId[i] = objId[n]; if (objId[n] == 0 && roadEdge[n]) roadEdge[i] = true; break;   // the ring belongs to the object (or bridge) it outlines
            }
        }
    }
    // rule: objects close to the water are mirrored on the surface, darker and tinted to the water, with a slight ripple
    static void Reflections(int maxLen)
    {
        var src = (int[])px.Clone(); var tint = new Dictionary<int, int>();
        for (int x = 0; x < W; x++) for (int y = 1; y < H; y++)
        {
            int i = y * W + x; if (kind[i] != 1) continue;
            int s = -1; for (int k = 1; k <= maxLen && y - k >= 0; k++) if (kind[(y - k) * W + x] != 1) { s = y - k + 1; break; }
            if (s < 0) continue;
            int dist = y - s; if (dist < 2) continue;              // keep the bank shadow line
            int sy = s - 1 - (dist - 2), sx = x + (((y >> 1) & 1) == 0 ? 0 : 1); // mirror around the shoreline, 1px ripple every other pair of rows
            if (sy < 0 || sx >= W) continue;
            int si = sy * W + sx; if (!stamped[si]) continue;
            int c = src[si], t;
            if (!tint.TryGetValue(c, out t)) { t = Nearest(Mix(Mul(c, 0.8), Water[1], 0.55)); tint[c] = t; }
            px[i] = t;
        }
    }
    static int Get(int x, int y) { x /= 2; y /= 2; return (x >= 0 && y >= 0 && x < W && y < H) ? px[y * W + x] : 0; }
    static bool WaterAt(int x, int y) { x = (x + OX) / 2; y = (y + OY) / 2; return x >= 0 && y >= 0 && x < W && y < H && kind[y * W + x] == 1; }
    static void Downsample()
    {
        int nw = W / 2, nh = H / 2; var np = new int[nw * nh]; var nk = new byte[nw * nh]; var nd = new float[nw * nh];
        for (int y = 0; y < nh; y++) for (int x = 0; x < nw; x++)
        {
            int a = px[(2 * y) * W + 2 * x], b = px[(2 * y) * W + 2 * x + 1], c = px[(2 * y + 1) * W + 2 * x], d = px[(2 * y + 1) * W + 2 * x + 1];
            int pick = a; if (b == c || b == d) pick = b; else if (c == d) pick = c; // majority of the 2x2 block
            np[y * nw + x] = pick; nk[y * nw + x] = kind[(2 * y) * W + 2 * x]; nd[y * nw + x] = wdist[(2 * y) * W + 2 * x] / 2f;
        }
        W = nw; H = nh; px = np; kind = nk; wdist = nd; downsampled = true; stamped = new bool[W * H]; owner = new int[W * H]; treeMask = new bool[W * H]; sunShadow = new bool[W * H]; objId = new int[W * H]; roadEdge = new bool[W * H];
    }

    static void DrawTree(double cx, double cy)
    {
        double r = TreeR(cx, cy); var pal = Species(cx, cy);
        double ccy = cy - r * 0.55; // crown centre a bit above the base (oblique)
        int ri = (int)Math.Ceiling(r + 1);
        for (int dy = -ri; dy <= ri; dy++) for (int dx = -ri; dx <= ri; dx++)
        {
            double e = 1 + (Hash((int)(cx * 3) + dx, (int)(cy * 3) + dy, 61) - 0.5) * 0.35;
            double nx = dx / r, ny = dy / (r * 0.92);
            double d2 = nx * nx + ny * ny; if (d2 > e) continue;
            // light from top-left
            double s = -(nx * 0.55 + ny * 0.85) + (Hash((int)cx + dx * 3, (int)cy + dy * 3, 62) - 0.5) * 0.5;
            int lv;
            if (d2 > e * 0.82 && ny > 0) lv = 0;
            else if (s > 0.55) lv = 4; else if (s > 0.15) lv = 3; else if (s > -0.35) lv = 2; else lv = 1;
            Put((int)NetRound(cx + dx), (int)NetRound(ccy + dy), pal[lv]);
        }
    }

    static void DrawHouse(int[] h)
    {
        int x0 = h[0] - h[2] / 2, x1 = x0 + h[2], yb = h[1], wallH = h[3], roofH = h[4]; bool tower = h[5] == 1;
        // drop shadow right/below
        for (int y = yb - wallH - roofH + 2; y <= yb + 1; y++) for (int x = x1; x <= x1 + 2; x++) if (x < W && y >= 0 && y < H) px[y * W + x] = Mul(px[y * W + x], 0.65);
        for (int x = x0 + 1; x <= x1 + 2; x++) { int y = yb + 1; if (x < W && y < H) px[y * W + x] = Mul(px[y * W + x], 0.7); }
        // wall
        for (int y = yb - wallH; y <= yb; y++) for (int x = x0; x < x1; x++)
        {
            int c = Wall[2]; if (x == x0) c = Wall[3]; if (x == x1 - 1) c = Wall[1]; if (y == yb) c = Wall[0];
            if (tower && (x - x0) % 4 == 2 && (y - (yb - wallH)) % 5 == 2) c = C("#2c2a2a");
            Put(x, y, c);
        }
        if (!tower) Put(x0 + h[2] / 2, yb - 1, C("#3a2a22")); Put(x0 + h[2] / 2, yb - 2, C("#3a2a22"));
        if (!tower) { Put(x0 + 2, yb - 2, C("#2f3540")); Put(x1 - 3, yb - 2, C("#2f3540")); }
        // roof (seen from above): back slope darker, ridge highlight, front slope lighter
        int ry0 = yb - wallH - roofH, ry1 = yb - wallH - 1;
        for (int y = ry0; y <= ry1; y++) for (int x = x0 - 1; x <= x1; x++)
        {
            double t = (y - ry0) / (double)Math.Max(1, roofH - 1);
            int c = t < 0.38 ? Roof[2] : Roof[3];
            if (Math.Abs(t - 0.38) < 0.12) c = Roof[4];
            if (x == x0 - 1 || x == x1) c = Roof[1];
            if (y == ry1) c = Roof[0];
            if (tower) { c = t < 0.5 ? Wall[3] : Wall[2]; if (y == ry0 && (x - x0) % 2 == 0) c = Wall[1]; if (x == x1) c = Wall[1]; if (y == ry1) c = Wall[0]; }
            Put(x, y, c);
        }
        if (!tower && h[2] >= 12) { int chx = x0 + h[2] - 4; Put(chx, ry0 - 1, Wall[1]); Put(chx, ry0, Wall[1]); Put(chx + 1, ry0 - 1, Wall[0]); Put(chx + 1, ry0, Wall[0]); }
        if (tower) { int cx = (x0 + x1) / 2; for (int y = ry0 - 4; y < ry0; y++) for (int x = cx - 3; x <= cx + 3; x++) { double t = (y - (ry0 - 4)) / 3.0; Put(x, y, Math.Abs(x - cx) <= (int)(t * 3) ? (t < 0.6 ? Roof[4] : Roof[2]) : px[Math.Max(0, Math.Min(W * H - 1, y * W + x))]); } }
    }

    // low stone curtain wall around a court (top face light, front face dark), gate gap at bottom centre
    static void DrawCourt(int x0, int y0, int x1, int y1)
    {
        int gate = (x0 + x1) / 2;
        for (int y = y0 + 1; y < y1; y++) for (int x = x0 + 1; x < x1; x++) Put(x, y, (Hash(x / 8, y / 6, 90) < 0.2) ? Stone[1] : PathC[0]);
        Action<int, int, bool> wallPx = (x, y, horiz) => { Put(x, y - 3, Stone[3]); Put(x, y - 2, Stone[2]); Put(x, y - 1, Stone[1]); Put(x, y, Stone[0]); if (horiz && x % 3 == 0) Put(x, y - 4, Stone[2]); };
        for (int x = x0; x <= x1; x++) { wallPx(x, y0, true); if (Math.Abs(x - gate) > 4) wallPx(x, y1, true); }
        for (int y = y0; y <= y1; y++) { wallPx(x0, y, false); wallPx(x1, y, false); }
        for (int x = gate - 4; x <= gate + 4; x++) Put(x, y1 + 1, PathC[1]);
    }

    static void DrawBridge(double[] b)
    {
        double len = Math.Sqrt((b[2] - b[0]) * (b[2] - b[0]) + (b[3] - b[1]) * (b[3] - b[1])); int n = (int)(len * 2);
        // the deck widens along (0.55, -0.85); for a bridge running nearly that way the deck would collapse to a thin line,
        // so it widens across the bridge instead
        double wx = 0.55, wy = -0.85;
        if (len > 0)
        {
            double dx = (b[2] - b[0]) / len, dy = (b[3] - b[1]) / len;
            if (Math.Abs(dx * wy - dy * wx) < 0.5) { wx = -dy; wy = dx; if (wy > 0) { wx = -wx; wy = -wy; } }
        }
        for (int s = 0; s <= n; s++)
        {
            double t = s / (double)n, x = b[0] + (b[2] - b[0]) * t, y = b[1] + (b[3] - b[1]) * t;
            double arch = DSin(t * Math.PI) * 3; // humped
            for (int w = -(int)b[4] / 2; w <= (int)b[4] / 2; w++)
            {
                int xx = (int)NetRound(x + w * wx), yy = (int)NetRound(y + w * wy - arch);
                int c = Stone[2]; if (Math.Abs(w) == (int)b[4] / 2) c = Stone[3]; if (w == (int)b[4] / 2) c = Stone[1];
                roadPut = true; Put(xx, yy, c); roadPut = false;   // the deck is road (layer export); its shadow on the water is not
                // underside shadow onto water
                int sy = yy + 6; if (WaterAt(xx, sy)) Put(xx, sy, Water[0]);
            }
        }
    }

    // Roads and bridges are planned on the raw water shape; RemoveSpecks and the shore noise move the final shoreline a
    // little. Each bridge end that ends up over water walks outward along the bridge until it stands on land (or gives
    // up after 24 px), so no bridge stops short in the water. Ends already on land are left exactly as planned.
    // An end that meets another bridge's end is a joint (a long crossing bent at the road's bend) and stays put.
    static void FitBridgesToLand()
    {
        var joint = new bool[bridges.Count * 2];
        for (int i = 0; i < bridges.Count; i++) for (int e = 0; e < 2; e++)
        {
            double x = bridges[i][e * 2], y = bridges[i][e * 2 + 1];
            for (int j = 0; j < bridges.Count && !joint[i * 2 + e]; j++)
            {
                if (j == i) continue;
                for (int f = 0; f < 2; f++) { double ddx = bridges[j][f * 2] - x, ddy = bridges[j][f * 2 + 1] - y; if (ddx * ddx + ddy * ddy < 9) joint[i * 2 + e] = true; }
            }
        }
        for (int i = 0; i < bridges.Count; i++) FitBridgeToLand(bridges[i], !joint[i * 2], !joint[i * 2 + 1]);
    }
    static void FitBridgeToLand(double[] b, bool fitStart, bool fitEnd)
    {
        double len = Math.Sqrt((b[2] - b[0]) * (b[2] - b[0]) + (b[3] - b[1]) * (b[3] - b[1])); if (len < 1e-6) return;
        double dx = (b[2] - b[0]) / len, dy = (b[3] - b[1]) / len;
        for (int k = 0; fitStart && k < 12 && WaterAt((int)NetRound(b[0]), (int)NetRound(b[1])); k++) { b[0] -= dx * 2; b[1] -= dy * 2; }
        for (int k = 0; fitEnd && k < 12 && WaterAt((int)NetRound(b[2]), (int)NetRound(b[3])); k++) { b[2] += dx * 2; b[3] += dy * 2; }
    }

    static void DrawBoat(int x, int y)
    {
        if (!WaterAt(x, y)) return;
        for (int dx = -3; dx <= 3; dx++) { Put(x + dx, y, C("#5a3a26")); Put(x + dx, y + 1, C("#3b271b")); }
        Put(x - 4, y, C("#6b4630")); Put(x + 4, y, C("#6b4630")); Put(x, y - 1, C("#c9c4b6")); Put(x, y - 2, C("#c9c4b6"));
        
    }

    static void Save(string path, int scale)
    {
        int sw = W * scale, sh = H * scale; var o = new int[sw * sh];
        for (int y = 0; y < sh; y++) for (int x = 0; x < sw; x++) o[y * sw + x] = px[(y / scale) * W + x / scale];
        Img.Save(path, sw, sh, o);
    }
}











































