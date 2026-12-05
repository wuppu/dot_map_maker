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
    internal static void SortNetFx<T>(List<T> list, Comparison<T> cmp)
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

    internal static int C(string hex) { return Convert.ToInt32(hex.TrimStart('#'), 16) | unchecked((int)0xFF000000); }
    internal static int R(int c) { return (c >> 16) & 255; } internal static int G(int c) { return (c >> 8) & 255; } internal static int B(int c) { return c & 255; }
    static int Mix(int a, int b, double t) { return unchecked((int)0xFF000000) | ((int)(R(a) + (R(b) - R(a)) * t) << 16) | ((int)(G(a) + (G(b) - G(a)) * t) << 8) | (int)(B(a) + (B(b) - B(a)) * t); }
    internal static int Mul(int a, double k) { return Mix(unchecked((int)0xFF000000), a, k); }

    // ---------- noise ----------
    public static int NoiseSalt = 0; // changes every noise field per seed (0 keeps the original look)
    internal static double Hash(int x, int y, int s) { unchecked { uint h = (uint)(x * 374761393 + y * 668265263 + (s + NoiseSalt) * 982451653); h = (h ^ (h >> 13)) * 1274126177u; h ^= h >> 16; return (h & 0xFFFFFF) / (double)0x1000000; } }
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
    internal static readonly int[] Water = { C("#2f3a4b"), C("#3a4659"), C("#465469"), C("#566479"), C("#6b788c"), C("#8590a2") };
    static readonly int Mud = C("#4a463b"), Bank = C("#5c5745"), Sand = C("#8b8268"), Sand2 = C("#9d937a");
    static readonly int[] Ground = { C("#5f5d4a"), C("#6c6a54"), C("#7a775f"), C("#878369") };
    static readonly int[] Grass = { C("#46523d"), C("#525e45"), C("#5f6a4d") };
    internal static readonly int[] PathC = { C("#7f7a64"), C("#948d74"), C("#a39b82") };
    internal static readonly int[] Stone = { C("#5d5f63"), C("#74777b"), C("#8c8f92"), C("#a5a7a8") };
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
            double mg = Math.Max(river[i][2], river[i + 1][2]) * 0.625 + 1;   // outside the segment's box by more than its widest half width: no hit
            if (x < Math.Min(river[i][0], river[i + 1][0]) - mg || x > Math.Max(river[i][0], river[i + 1][0]) + mg || y < Math.Min(river[i][1], river[i + 1][1]) - mg || y > Math.Max(river[i][1], river[i + 1][1]) + mg) continue;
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
    public static int VillageSeed = 0;          // the villages' own random stream (user choice: the app draws a new one for every map it makes, so one seed keeps its land, lakes, river and castle while the villages, their houses, roads and names change); 0 = from the map seed as before
    public static double VillageAmount = 1.0;   // how many villages, waterside and forest, as a share of the usual number (0.25..1; user choice: no more than 100 %)
    public static string VillageSize = "medium"; // per village: small / medium / large / xlarge / xxlarge / huge / mixed, or a list "xxlarge,small,small" (random layout only)
    static List<object[]> genB = new List<object[]>(); // name, angle, x, y (core coords)
    static int manorX = 85, manorY = 84;               // the castle's centre (core coords; was the manor court's)
    // The castle (user choice, in place of the old manor on every map): two pictures, the back (keep and inner walls)
    // standing at manorY - 4 and the front wall at manorY + 20, so walkers in its court pass between them. It covers
    // about manorX +-53 and manorY - 74 .. manorY + 20. The old manor (court + six buildings) now stands in the middle
    // of every huge village (villageManors), as a landmark.
    public const string CastleBack = "buildings/castle_back", CastleFront = "buildings/castle_front";
    static readonly List<int[]> villageManors = new List<int[]>();   // old manor courts (core centre) in huge villages
    // the castle's ground and every village manor's: no house, landmark, mine or lamp there
    static bool InManorGrounds(int x, int y)
    {
        if (Math.Abs(x - manorX) < 66 && y > manorY - 92 && y < manorY + 70) return true;
        foreach (var vm in villageManors) if (Math.Abs(x - vm[0]) < 50 && y > vm[1] - 40 && y < vm[1] + 70) return true;
        return false;
    }
    static bool WaterAt0(double x, double y) { return WaterShape((int)x, (int)y); }
    // IsWaterShape remembered per core pixel over the canvas: the same spots are asked again and again (house tries, the
    // road grid, the kinds pass) and the answer can't change once the lakes and rivers are set. Cleared whenever they
    // change (ResetState, GenLayout, a new river). 0 unknown, 1 land, 2 water.
    static byte[] waterMemo; static int memoX0, memoY0, memoW, memoH;
    static bool WaterShape(int x, int y)
    {
        if (waterMemo == null) { memoX0 = -OX; memoY0 = -OY; memoW = MapW; memoH = MapH; waterMemo = new byte[memoW * memoH]; }
        int mx = x - memoX0, my = y - memoY0;
        if (mx < 0 || my < 0 || mx >= memoW || my >= memoH) return IsWaterShape(x, y);
        int i = my * memoW + mx; byte v = waterMemo[i];
        if (v == 0) { v = IsWaterShape(x, y) ? (byte)2 : (byte)1; waterMemo[i] = v; }
        return v == 2;
    }

    // ---------- roads and water (random layout) ----------
    public static double MaxBridge = 140;   // longest water crossing a bridge may span (core px); wider water is avoided
    // Roads are searched, not drawn: the cheapest path (Dijkstra) on an RG px grid over the canvas.
    //   land step: its length, x5 right next to the water and x2 one cell further, so roads keep off the shore;
    //   water: only by a straight bridge from solid land (SolidLand cells from the water) across one stretch of water
    //   (thin land inside it is crossed too) to the first solid land beyond, at most MaxBridge long, with water on both
    //   sides of its middle; it costs BridgeCost + BridgeLenCost per px of water, so a detour shorter than that wins and
    //   needless bridges are not built;
    //   blocked: the plaza inside its ring, the manor court, a 6 px canvas margin.
    // A search starts at the place and stops at the first cell of the network (a road, the plaza ring, the manor gate),
    // so a road meets the nearest point of the network. The cell path is pulled straight wherever the straight line stays
    // clear of the shore, then rounded into curves (Chaikin); bridges stay straight.
    public static double BridgeCost = 60, BridgeLenCost = 4;
    const int RG = 4, SolidLand = 3;
    static int rgW, rgH, rgX0, rgY0;
    static bool[] rgWater, rgBlock, rgGoal;
    static int[] rgDist;
    static List<double[]>[] rgBridges;
    static double[] rgCost; static int[] rgPrev, rgPrevBr; static bool[] rgDone;   // RgSearch's work arrays
    static double[] rgDirX, rgDirY;
    static void RoadGridInit(int cx0, int cx1, int cy0, int cy1)
    {
        rgX0 = cx0; rgY0 = cy0; rgW = (cx1 - cx0) / RG + 1; rgH = (cy1 - cy0) / RG + 1;
        int n = rgW * rgH; rgWater = new bool[n]; rgBlock = new bool[n]; rgGoal = new bool[n]; rgDist = new int[n]; rgBridges = new List<double[]>[n];
        rgDirX = new double[16]; rgDirY = new double[16];
        for (int k = 0; k < 16; k++) { rgDirX[k] = DCos(k * Math.PI / 8); rgDirY[k] = DSin(k * Math.PI / 8); }
        var q = new int[n]; int qh = 0, qt = 0;
        for (int gy = 0; gy < rgH; gy++) for (int gx = 0; gx < rgW; gx++)
        {
            int i = gy * rgW + gx, x = rgX0 + gx * RG, y = rgY0 + gy * RG;
            rgWater[i] = WaterAt0(x, y);
            rgBlock[i] = PlazaD(x, y) < 0.95 || (Math.Abs(x - manorX) <= 56 && y > manorY - 78 && y < manorY + 22) || x < cx0 + 6 || x > cx1 - 6 || y < cy0 + 6 || y > cy1 - 6;
            foreach (var vm in villageManors) if (Math.Abs(x - vm[0]) <= 50 && y > vm[1] - 48 && y < vm[1] + 30) rgBlock[i] = true;
            foreach (var mp in minesAt) if (Math.Abs(x - mp[0]) <= 24 && y > mp[1] - 36 && y < mp[1] + 14) rgBlock[i] = true;   // roads go round a mine   // a village manor (court, towers and keep, a margin round them): roads reach only its gate
            if (rgWater[i]) { rgDist[i] = 0; q[qt++] = i; } else rgDist[i] = 99;
        }
        while (qh < qt)   // cells to the nearest water cell (8 neighbours), up to 8
        {
            int i = q[qh++], gx = i % rgW, gy = i / rgW;
            if (rgDist[i] >= 8) continue;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                int nx = gx + dx, ny = gy + dy; if (nx < 0 || ny < 0 || nx >= rgW || ny >= rgH) continue;
                int j = ny * rgW + nx; if (rgDist[j] > rgDist[i] + 1) { rgDist[j] = rgDist[i] + 1; q[qt++] = j; }
            }
        }
    }
    static int RgCell(double x, double y)
    {
        int gx = (int)Math.Floor((x - rgX0) / RG + 0.5), gy = (int)Math.Floor((y - rgY0) / RG + 0.5);
        return gx < 0 || gy < 0 || gx >= rgW || gy >= rgH ? -1 : gy * rgW + gx;
    }
    static double RgX(int i) { return rgX0 + (i % rgW) * RG; }
    static double RgY(int i) { return rgY0 + (i / rgW) * RG; }
    static double RgMult(int i) { return rgDist[i] <= 1 ? 5 : rgDist[i] == 2 ? 2 : 1; }
    // straight bridges that start at cell i: { dirX, dirY, landing cell, water length, length to the landing cell }
    static List<double[]> RgBridgeEdges(int i)
    {
        if (rgBridges[i] != null) return rgBridges[i];
        var list = new List<double[]>(); rgBridges[i] = list;
        if (rgWater[i] || rgBlock[i] || rgDist[i] != SolidLand) return list;
        double x = RgX(i), y = RgY(i);
        for (int k = 0; k < 16; k++)
        {
            double dx = rgDirX[k], dy = rgDirY[k], entry = -1, exit = -1; int land = -1;
            for (double s = 2; s <= MaxBridge + 40; s += 2)
            {
                int c = RgCell(x + dx * s, y + dy * s); if (c < 0 || rgBlock[c]) break;
                if (rgWater[c]) { if (entry < 0) entry = s; exit = s; if (s - entry > MaxBridge) break; continue; }
                if (entry < 0) { if (s > 20) break; continue; }   // still on the near shore
                if (rgDist[c] >= SolidLand) { land = c; break; }   // the first solid land beyond the water
                if (s - entry > MaxBridge) break;                  // thin land inside the crossing: keep going
            }
            if (land < 0) continue;
            double wl = exit - entry + 2; if (wl > MaxBridge) continue;
            double m = (entry + exit) / 2, mx = x + dx * m, my = y + dy * m;   // a real crossing: water on both sides of its middle
            int c1 = RgCell(mx - dy * 12, my + dx * 12), c2 = RgCell(mx + dy * 12, my - dx * 12);
            if (c1 < 0 || c2 < 0 || !rgWater[c1] || !rgWater[c2]) continue;
            double lx = RgX(land) - x, ly = RgY(land) - y;
            list.Add(new[]{ dx, dy, land, wl, Math.Sqrt(lx * lx + ly * ly) });
        }
        return list;
    }
    // binary heap (cost, then cell index: ties never depend on the runtime)
    static bool HeapLess(List<double> k, List<int> v, int a, int b) { return k[a] < k[b] || (k[a] == k[b] && v[a] < v[b]); }
    static void HeapSwap(List<double> k, List<int> v, int a, int b) { double tk = k[a]; k[a] = k[b]; k[b] = tk; int tv = v[a]; v[a] = v[b]; v[b] = tv; }
    static void HeapPush(List<double> k, List<int> v, double key, int val)
    {
        k.Add(key); v.Add(val); int i = k.Count - 1;
        while (i > 0) { int p = (i - 1) / 2; if (!HeapLess(k, v, i, p)) break; HeapSwap(k, v, i, p); i = p; }
    }
    static int HeapPop(List<double> k, List<int> v, out double key)
    {
        key = k[0]; int val = v[0], last = k.Count - 1;
        k[0] = k[last]; v[0] = v[last]; k.RemoveAt(last); v.RemoveAt(last);
        int i = 0;
        while (true)
        {
            int l = 2 * i + 1, r = l + 1, m = i;
            if (l < k.Count && HeapLess(k, v, l, m)) m = l;
            if (r < k.Count && HeapLess(k, v, r, m)) m = r;
            if (m == i) break; HeapSwap(k, v, i, m); i = m;
        }
        return val;
    }
    // cheapest road from cell src to the nearest goal cell: the cells (src first) and, per cell, the bridge that reached it (-1: walked)
    static List<int> RgSearch(int src, List<int> via)
    {
        // one set of work arrays for every search of this grid (a 4x map runs dozens of searches over 800k cells: fresh
        // arrays each time piled up hundreds of MB of garbage)
        int n = rgW * rgH;
        if (rgCost == null || rgCost.Length != n) { rgCost = new double[n]; rgPrev = new int[n]; rgPrevBr = new int[n]; rgDone = new bool[n]; }
        var cost = rgCost; var prev = rgPrev; var prevBr = rgPrevBr; var done = rgDone;
        for (int i = 0; i < n; i++) { cost[i] = double.MaxValue; prev[i] = -1; prevBr[i] = -1; done[i] = false; }
        var hk = new List<double>(); var hv = new List<int>();
        cost[src] = 0; HeapPush(hk, hv, 0, src);
        int found = -1;
        while (hk.Count > 0)
        {
            double cc; int c = HeapPop(hk, hv, out cc);
            if (done[c] || cc > cost[c]) continue;
            done[c] = true;
            if (rgGoal[c]) { found = c; break; }
            int gx = c % rgW, gy = c / rgW;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                int nx = gx + dx, ny = gy + dy; if (nx < 0 || ny < 0 || nx >= rgW || ny >= rgH) continue;
                int j = ny * rgW + nx; if (done[j] || rgWater[j] || (rgBlock[j] && !rgGoal[j])) continue;
                double step = (dx != 0 && dy != 0 ? RG * 1.4142135623730951 : RG) * 0.5 * (RgMult(c) + RgMult(j));
                if (cc + step < cost[j]) { cost[j] = cc + step; prev[j] = c; prevBr[j] = -1; HeapPush(hk, hv, cost[j], j); }
            }
            var br = RgBridgeEdges(c);
            for (int b = 0; b < br.Count; b++)
            {
                int j = (int)br[b][2]; if (done[j]) continue;
                double step = (br[b][4] - br[b][3]) + BridgeCost + br[b][3] * BridgeLenCost;
                if (cc + step < cost[j]) { cost[j] = cc + step; prev[j] = c; prevBr[j] = b; HeapPush(hk, hv, cost[j], j); }
            }
        }
        if (found < 0) return null;
        var path = new List<int>(); via.Clear();
        for (int c = found; c >= 0; c = prev[c]) { path.Add(c); via.Add(prevBr[c]); }
        path.Reverse(); via.Reverse();
        return path;
    }
    // a straight piece of road is clear when it keeps off water, blocked ground and the shore (within 10 px of a run's
    // own end it may come close: bridge heads, the plaza ring, a village by the water)
    static bool RgClear(double ax, double ay, double bx, double by, bool endA, bool endB)
    {
        double len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)); int steps = (int)(len / 2) + 1;
        for (int s = 0; s <= steps; s++)
        {
            double u = s / (double)steps;
            if ((endA && u * len < 10) || (endB && (1 - u) * len < 10)) continue;
            int c = RgCell(ax + (bx - ax) * u, ay + (by - ay) * u);
            if (c < 0 || rgWater[c] || (rgBlock[c] && !rgGoal[c]) || rgDist[c] < 2) return false;
        }
        return true;
    }
    // a rounded road only has to stay out of the water and off blocked ground (it may pass close to a shore)
    static bool RgRunClear(List<double[]> p)
    {
        for (int k = 0; k + 1 < p.Count; k++)
        {
            double ax = p[k][0], ay = p[k][1], bx = p[k + 1][0], by = p[k + 1][1], len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            int steps = (int)(len / 2) + 1;
            for (int s = 0; s <= steps; s++)
            {
                double u = s / (double)steps;
                if ((k == 0 && u * len < 6) || (k + 2 == p.Count && (1 - u) * len < 6)) continue;
                int c = RgCell(ax + (bx - ax) * u, ay + (by - ay) * u);
                if (c < 0 || rgWater[c] || (rgBlock[c] && !rgGoal[c])) return false;
            }
        }
        return true;
    }
    // long straight pieces get a gentle wander: a point every ~36 px pushed sideways by noise (up to 7 px) where the
    // ground allows, so a road over open land isn't ruled straight
    static List<double[]> RgWiggle(List<double[]> p)
    {
        var o = new List<double[]>(); o.Add(p[0]);
        for (int k = 0; k + 1 < p.Count; k++)
        {
            double ax = p[k][0], ay = p[k][1], bx = p[k + 1][0], by = p[k + 1][1], len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            int n = (int)(len / 44);
            for (int m = 1; m < n; m++)
            {
                double u = m / (double)n, x = ax + (bx - ax) * u, y = ay + (by - ay) * u;
                double off = (Fbm(x * 0.015, y * 0.015, 53, 2) - 0.5) * 48, nx = -(by - ay) / len, ny = (bx - ax) / len;
                int c = RgCell(x + nx * off, y + ny * off);
                if (c >= 0 && !rgWater[c] && !rgBlock[c] && rgDist[c] >= 2) { x += nx * off; y += ny * off; }
                o.Add(new[]{ x, y });
            }
            o.Add(p[k + 1]);
        }
        return o;
    }
    // drop every corner the straight line can skip (protected points stay: they line a road up with its bridge)
    static List<double[]> RgPull(List<double[]> run, List<bool> prot)
    {
        var o = new List<double[]>(); o.Add(run[0]); int i = 0, last = run.Count - 1;
        while (i < last)
        {
            int lim = last; for (int k = i + 1; k < last; k++) if (prot[k]) { lim = k; break; }
            int j = lim;
            while (j > i + 1 && !RgClear(run[i][0], run[i][1], run[j][0], run[j][1], i == 0, j == last)) j--;
            o.Add(run[j]); i = j;
        }
        return o;
    }
    // corner cutting: each pass replaces a corner by two points at 1/4 and 3/4 of its sides; both ends stay
    static List<double[]> Chaikin(List<double[]> p, int passes)
    {
        for (int it = 0; it < passes && p.Count >= 3; it++)
        {
            var q = new List<double[]>(); q.Add(p[0]);
            for (int k = 0; k + 1 < p.Count; k++)
            {
                double ax = p[k][0], ay = p[k][1], bx = p[k + 1][0], by = p[k + 1][1];
                if (k > 0) q.Add(new[]{ ax * 0.75 + bx * 0.25, ay * 0.75 + by * 0.25 });
                if (k + 2 < p.Count) q.Add(new[]{ ax * 0.25 + bx * 0.75, ay * 0.25 + by * 0.75 });
            }
            q.Add(p[p.Count - 1]); p = q;
        }
        return p;
    }
    // cell path -> road polyline from the place (sx, sy) to the junction (ex, ey), with its bridges (x0, y0, x1, y1)
    static List<double[]> RgShape(List<int> path, List<int> via, double sx, double sy, double ex, double ey, List<double[]> outBridges)
    {
        var runs = new List<List<double[]>>(); var prots = new List<List<bool>>();
        var cur = new List<double[]>(); var prot = new List<bool>(); cur.Add(new[]{ sx, sy }); prot.Add(false);
        for (int k = 1; k < path.Count; k++)
        {
            int c = path[k];
            if (via[k] < 0) { cur.Add(new[]{ RgX(c), RgY(c) }); prot.Add(false); continue; }
            // a bridge from path[k-1] to c: its exact ends on the water shape, 8 px onto each shore
            int c0 = path[k - 1]; var rec = RgBridgeEdges(c0)[via[k]];
            double x = RgX(c0), y = RgY(c0), dx = rec[0], dy = rec[1], reach = rec[4], en = -1, ex2 = -1;
            for (double s = 0; s <= reach; s += 1) if (WaterAt0(x + dx * s, y + dy * s)) { if (en < 0) en = s; ex2 = s; }
            if (en < 0) { en = reach * 0.4; ex2 = reach * 0.6; }
            double a0 = Math.Max(0, en - 8), b0 = Math.Min(reach, ex2 + 8);
            double[] A = { x + dx * a0, y + dy * a0 }, B = { x + dx * b0, y + dy * b0 };
            if (cur.Count > 1) prot[prot.Count - 1] = true;   // the cell before the bridge lines the road up with it
            cur.Add(A); prot.Add(false); runs.Add(cur); prots.Add(prot);
            outBridges.Add(new[]{ A[0], A[1], B[0], B[1] });
            cur = new List<double[]>(); prot = new List<bool>();
            cur.Add(B); prot.Add(false); cur.Add(new[]{ RgX(c), RgY(c) }); prot.Add(true);
        }
        cur.Add(new[]{ ex, ey }); prot.Add(false); runs.Add(cur); prots.Add(prot);
        var line = new List<double[]>();
        for (int r = 0; r < runs.Count; r++)
        {
            var straight = RgPull(runs[r], prots[r]);
            var round = Chaikin(RgWiggle(straight), 3);
            if (!RgRunClear(round)) round = Chaikin(straight, 3);
            if (!RgRunClear(round)) round = straight;
            foreach (var p in round)
            {
                if (line.Count > 0) { var l = line[line.Count - 1]; if (Math.Abs(l[0] - p[0]) < 0.01 && Math.Abs(l[1] - p[1]) < 0.01) continue; }
                line.Add(p);
            }
        }
        return line;
    }
    // a river polyline through its control points, rounded (Catmull-Rom, 8 steps a span) and meandering a little
    // (noise along its length, none at its ends): no straight canals
    static List<double[]> SmoothRiver(List<double[]> pts)
    {
        var o = new List<double[]>(); int n = pts.Count;
        for (int i = 0; i + 1 < n; i++)
            for (int s = 0; s < 8 || (i + 2 == n && s == 8); s++)
            {
                double t = s / 8.0, t2 = t * t, t3 = t2 * t;
                var p0 = pts[Math.Max(0, i - 1)]; var p1 = pts[i]; var p2 = pts[i + 1]; var p3 = pts[Math.Min(n - 1, i + 2)];
                double x = 0.5 * (2 * p1[0] + (p2[0] - p0[0]) * t + (2 * p0[0] - 5 * p1[0] + 4 * p2[0] - p3[0]) * t2 + (3 * p1[0] - p0[0] - 3 * p2[0] + p3[0]) * t3);
                double y = 0.5 * (2 * p1[1] + (p2[1] - p0[1]) * t + (2 * p0[1] - 5 * p1[1] + 4 * p2[1] - p3[1]) * t2 + (3 * p1[1] - p0[1] - 3 * p2[1] + p3[1]) * t3);
                o.Add(new[]{ x, y, p1[2] + (p2[2] - p1[2]) * t });
            }
        double total = 0; var arc = new double[o.Count];
        for (int k = 1; k < o.Count; k++) { double dx = o[k][0] - o[k - 1][0], dy = o[k][1] - o[k - 1][1]; total += Math.Sqrt(dx * dx + dy * dy); arc[k] = total; }
        var m = new List<double[]>();
        for (int k = 0; k < o.Count; k++)
        {
            int a = Math.Max(0, k - 1), b = Math.Min(o.Count - 1, k + 1);
            double tx = o[b][0] - o[a][0], ty = o[b][1] - o[a][1], tl = Math.Sqrt(tx * tx + ty * ty) + 1e-9;
            double u = total > 0 ? arc[k] / total : 0, fade = Math.Min(1, Math.Min(u, 1 - u) * 6);
            double off = (Fbm(arc[k] * 0.012, 3.7, 41, 3) - 0.5) * 44 * fade;
            m.Add(new[]{ o[k][0] - ty / tl * off, o[k][1] + tx / tl * off, o[k][2] });
        }
        return m;
    }
    // a straight line over land, as the walkers test it (DotMapWalkers.WetCrossed): no water (nor off the map) on the
    // map pixels it passes through between its two end pixels (a grid walk over map pixels; a map pixel is water as its
    // even core pixel is, as Downsample takes it)
    static bool DryLine0(double ax, double ay, double bx, double by)
    {
        double u0 = (ax + OX) / 2, v0 = (ay + OY) / 2, u1 = (bx + OX) / 2, v1 = (by + OY) / 2;
        int x = (int)Math.Floor(u0), y = (int)Math.Floor(v0), xe = (int)Math.Floor(u1), ye = (int)Math.Floor(v1);
        double du = u1 - u0, dv = v1 - v0; int sx = du > 0 ? 1 : -1, sy = dv > 0 ? 1 : -1;
        double tdx = du != 0 ? Math.Abs(1 / du) : double.MaxValue, tdy = dv != 0 ? Math.Abs(1 / dv) : double.MaxValue;
        double tx = du != 0 ? (du > 0 ? x + 1 - u0 : u0 - x) * tdx : double.MaxValue, ty = dv != 0 ? (dv > 0 ? y + 1 - v0 : v0 - y) * tdy : double.MaxValue;
        int nw = MapW / 2, nh = MapH / 2;
        for (int guard = Math.Abs(xe - x) + Math.Abs(ye - y); guard > 0; guard--)
        {
            if (tx < ty) { x += sx; tx += tdx; } else { y += sy; ty += tdy; }
            if (x == xe && y == ye) return true;
            if (x < 0 || y < 0 || x >= nw || y >= nh || WaterAt0(2 * x - OX, 2 * y - OY)) return false;   // (off the map counts as water)
        }
        return true;
    }
    // a road reached from this point in a straight line over land, as a walker steps from its door to the road: one of
    // the RoadReachPoints nearest points of the roads and bridges, 2 px apart (about as far along the roads as the
    // walkers' 64 nearest segments reach; a farther one means a long walk round, and the walkers take it as no road). A
    // door on the water (a boathouse's jetty) starts from the nearest dry ground.
    const int RoadReachPoints = 200;
    static bool RoadReach(int x, int y)
    {
        x = Math.Max(-OX + 1, Math.Min(MapW - OX - 2, x)); y = Math.Max(-OY + 1, Math.Min(MapH - OY - 2, y));   // (a door is kept on the map)
        if (WaterAt0(x, y))
        {
            bool found = false;
            for (int r = 2; r <= 16 && !found; r += 2)
                for (int k = 0; k < 16 && !found; k++)
                {
                    int qx = x + (int)NetRound(DCos(k * Math.PI / 8) * r), qy = y + (int)NetRound(DSin(k * Math.PI / 8) * r);
                    if (!WaterAt0(qx, qy)) { x = qx; y = qy; found = true; }
                }
        }
        var cand = new List<double[]>();   // { squared distance, x, y }, nearest first (ties: in road order), at most RoadReachPoints
        for (int k = 0; k < paths.Count + bridges.Count; k++)
        {
            var p = k < paths.Count ? paths[k] : bridges[k - paths.Count];
            double t, far = cand.Count == RoadReachPoints ? cand[RoadReachPoints - 1][0] : double.MaxValue;
            double sd = SegDist(x, y, p[0], p[1], p[2], p[3], out t); if (sd * sd > far) continue;
            double len = Math.Sqrt((p[2] - p[0]) * (p[2] - p[0]) + (p[3] - p[1]) * (p[3] - p[1]));
            for (double s = 0; s <= len + 1e-9; s += 2)
            {
                double u = len > 0 ? s / len : 0, qx = p[0] + (p[2] - p[0]) * u, qy = p[1] + (p[3] - p[1]) * u, d2 = (qx - x) * (qx - x) + (qy - y) * (qy - y);
                if (cand.Count == RoadReachPoints && d2 >= cand[RoadReachPoints - 1][0]) continue;
                int at = cand.Count; while (at > 0 && cand[at - 1][0] > d2) at--;
                cand.Insert(at, new[]{ d2, qx, qy });
                if (cand.Count > RoadReachPoints) cand.RemoveAt(RoadReachPoints);
            }
        }
        foreach (var c in cand) if (DryLine0(x, y, c[1], c[2])) return true;
        return false;
    }
    // a building's box around its foot, in core px (sprite box with its outline, from the pack sprites): half width,
    // reach above the foot, reach below it
    // Would this building's picture touch a road? Tested on its real sprite at this angle, one pixel wider all round (its
    // outline ring), native pixel by native pixel, the way the terrain will come out: a native pixel is road when its
    // core point is within the road's half width + 0.8 (the edge noise) of a segment, and its worn edge is one native
    // pixel (2.83 core px) more. x, y: the foot in core coordinates (as Stamp takes it).
    static bool SpriteNearRoad(string name, int angle, int x, int y)
    {
        var s = GetSpr(name, angle); int ox = (x + OX) / 2 - s.fx, oy = (y + OY) / 2 - s.fy;
        double cx0 = 2 * (ox - 1) - OX, cy0 = 2 * (oy - 1) - OY, cx1 = 2 * (ox + s.w) - OX, cy1 = 2 * (oy + s.h) - OY;
        var segs = new List<double[]>();
        foreach (var p in paths) { double m = p[4] * 0.5 + 4; if (cx1 < Math.Min(p[0], p[2]) - m || cx0 > Math.Max(p[0], p[2]) + m || cy1 < Math.Min(p[1], p[3]) - m || cy0 > Math.Max(p[1], p[3]) + m) continue; segs.Add(new[]{ p[0], p[1], p[2], p[3], m }); }
        foreach (var b in bridges) { double m = b[4] * 0.5 + 5; if (cx1 < Math.Min(b[0], b[2]) - m || cx0 > Math.Max(b[0], b[2]) + m || cy1 < Math.Min(b[1], b[3]) - m || cy0 > Math.Max(b[1], b[3]) + m) continue; segs.Add(new[]{ b[0], b[1], b[2], b[3], m }); }
        if (segs.Count == 0) return false;
        for (int sy = -1; sy <= s.h; sy++) for (int sx = -1; sx <= s.w; sx++)
        {
            bool near = false;   // this pixel or one beside it is part of the picture
            for (int dy = -1; dy <= 1 && !near; dy++) for (int dx = -1; dx <= 1 && !near; dx++)
            {
                int qx = sx + dx, qy = sy + dy;
                if (qx >= 0 && qy >= 0 && qx < s.w && qy < s.h && s.p[qy * s.w + qx] != 0) near = true;
            }
            if (!near) continue;
            double px0 = 2 * (ox + sx) - OX, py0 = 2 * (oy + sy) - OY;
            foreach (var g in segs) { double t; if (SegDist(px0, py0, g[0], g[1], g[2], g[3], out t) < g[4]) return true; }
        }
        return false;
    }
    // the pixels (world px, core resolution) of a building's picture and its ring: roads stop there (buildings that stay
    // where they are: the manor, the hand-made map's houses)
    static void MarkNoRoad(bool[] mask, string name, int angle, int x, int y)
    {
        var s = GetSpr(name, angle); int ox = (x + OX) / 2 - s.fx, oy = (y + OY) / 2 - s.fy;
        for (int sy = 0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++)
        {
            if (s.p[sy * s.w + sx] == 0) continue;
            for (int dy = -2; dy <= 2; dy++) for (int dx = -2; dx <= 2; dx++)   // the ring, and the road's worn edge beyond it
            {
                int nx = ox + sx + dx, ny = oy + sy + dy;
                for (int by = 0; by < 2; by++) for (int bx = 0; bx < 2; bx++)
                {
                    int wx = nx * 2 + bx, wy = ny * 2 + by;
                    if (wx >= 0 && wy >= 0 && wx < W && wy < H) mask[wy * W + wx] = true;
                }
            }
        }
    }

    static void HouseBox(string name, out int hw, out int up, out int down)
    {
        if (name.EndsWith("coastal_outbuilding", StringComparison.Ordinal)) { hw = 9; up = 14; down = 6; }
        else if (name.EndsWith("cottage_angled", StringComparison.Ordinal)) { hw = 14; up = 14; down = 6; }
        else if (name.EndsWith("cottage_front", StringComparison.Ordinal)) { hw = 11; up = 12; down = 6; }
        else if (name.EndsWith("warehouse", StringComparison.Ordinal)) { hw = 16; up = 18; down = 8; }
        else if (name.EndsWith("island_tower", StringComparison.Ordinal)) { hw = 10; up = 22; down = 4; }
        else if (name.EndsWith("central_keep", StringComparison.Ordinal)) { hw = 18; up = 26; down = 12; }
        else if (SpecialFamily(name) >= 0 || name.StartsWith("lamps/", StringComparison.Ordinal) || name == MineName || name.StartsWith("buildings/castle_", StringComparison.Ordinal)) AutoBox(name, out hw, out up, out down);
        else { hw = 14; up = 18; down = 8; }
    }
    // the box of a newer sprite, measured from its front view (core px, like the table above: half width without the
    // outline, height above and below the foot at sprite row 23, column 16)
    static Dictionary<string, int[]> autoBox = new Dictionary<string, int[]>();
    static void AutoBox(string name, out int hw, out int up, out int down)
    {
        int[] b;
        if (!autoBox.TryGetValue(name, out b))
        {
            // the widest of its views: a special building turns to its facing after it is placed, and its diagonal views
            // are up to 6 px wider than the front (they piled into their neighbours when measured from the front only)
            b = new[]{ 2, 2, 2 };
            int nAng = SpecialFamily(name) >= 0 ? Angles.Length : 1;
            for (int ai = 0; ai < nAng; ai++)
            {
                var s = GetSpr(name, Angles[ai]); int x0 = 999, x1 = -1, y0 = 999, y1 = -1;
                for (int y = 0; y < s.h; y++) for (int x = 0; x < s.w; x++) if (s.p[y * s.w + x] != 0) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
                if (x1 < 0) continue;
                b[0] = Math.Max(b[0], Math.Max(1, Math.Max(s.fx - x0, x1 + 1 - s.fx) * 2 - 1));
                b[1] = Math.Max(b[1], Math.Max(2, (s.fy - y0) * 2)); b[2] = Math.Max(b[2], Math.Max(2, (y1 - s.fy + 1) * 2));
            }
            autoBox[name] = b;
        }
        hw = b[0]; up = b[1]; down = b[2];
    }
    // Two houses clash only when their ground footprints overlap: the floor each stands on, its sprite width without the
    // outline, from the front wall (the foot) back 40% of its height. Roofs and walls may overlap in the picture (a house
    // in front covers part of the one behind, as the oblique view allows); two houses never stand on the same ground.
    // the box for the overlap test: the widest and tallest of a building's eight views (a house is placed before it turns
    // to its facing; a long building seen from the side stood far deeper than its front-view box and piled into its
    // neighbours). Pictures with only a front view (mine, castle) keep it.
    static Dictionary<string, int[]> overlapBox = new Dictionary<string, int[]>();
    static void OverlapBox(string name, out int hw, out int up, out int down)
    {
        int[] b;
        if (name == MineName || name.StartsWith("buildings/castle_", StringComparison.Ordinal) || name.StartsWith("lamps/", StringComparison.Ordinal)) { HouseBox(name, out hw, out up, out down); return; }
        if (!overlapBox.TryGetValue(name, out b))
        {
            int h0, u0, d0; HouseBox(name, out h0, out u0, out d0); b = new[]{ h0, u0, d0 };
            foreach (int ang in Angles)
            {
                var s = GetSpr(name, ang); int x0 = 999, x1 = -1, y0 = 999, y1 = -1;
                for (int y = 0; y < s.h; y++) for (int x = 0; x < s.w; x++) if (s.p[y * s.w + x] != 0) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
                if (x1 < 0) continue;
                b[0] = Math.Max(b[0], Math.Max(s.fx - x0, x1 + 1 - s.fx) * 2 - 1); b[1] = Math.Max(b[1], (s.fy - y0) * 2); b[2] = Math.Max(b[2], (y1 - s.fy + 1) * 2);
            }
            overlapBox[name] = b;
        }
        hw = b[0]; up = b[1]; down = b[2];
    }
    static bool HousesOverlap(string na, int xa, int ya, string nb, int xb, int yb)
    {
        int ha, ua, da, hb, ub, db; OverlapBox(na, out ha, out ua, out da); OverlapBox(nb, out hb, out ub, out db);
        // footprints (half the height deep) keep at least two map pixels (4 core px) apart (user choice: 40% and one pixel
        // let roofs and walls pile into each other, 60% and three pixels thinned the villages too much)
        double fa = ha - 2, fb = hb - 2, ba = ua * 0.5, bb = ub * 0.5, gap = 4;
        return xa - fa < xb + fb + gap && xb - fb < xa + fa + gap && ya - ba < yb + 2 + gap && yb - bb < ya + 2 + gap;
    }
    // water within `margin` px of a house's ground footprint (houses keep a strip of shore in front of them)
    public static int HouseShoreGap = 8;
    static bool HouseNearWater(string name, int x, int y, int margin)
    {
        int hw, up, down; HouseBox(name, out hw, out up, out down);
        int y0 = y - (int)(up * 0.4) - margin, y1 = y + 2 + margin;
        for (int yy = y0; yy <= y1; yy += 4) for (int xx = x - hw - margin; xx <= x + hw + margin; xx += 4) if (WaterAt0(xx, yy)) return true;
        return false;
    }
    // distance from a point to a building's box (0 inside)
    static double HouseBoxDist(double x, double y, string name, int bx, int by)
    {
        int hw, up, down; HouseBox(name, out hw, out up, out down);
        double dx = Math.Max(0, Math.Max(bx - hw - x, x - (bx + hw))), dy = Math.Max(0, Math.Max(by - up - y, y - (by + down)));
        return Math.Sqrt(dx * dx + dy * dy);
    }
    static bool ManorSpotDry(int mx, int my)
    {
        for (int dy = -76; dy <= 24; dy += 8) for (int dx = -56; dx <= 56; dx += 8) if (WaterAt0(mx + dx, my + dy) || PlazaD(mx + dx, my + dy) < 1.05) return false;   // the castle's whole ground
        return true;
    }
    static void GenLayout(Random r)
    {
        lakes.Clear(); river.Clear(); river2.Clear(); paths.Clear(); bridges.Clear(); genB.Clear(); waterMemo = null;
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
                var sm = ok ? SmoothRiver(pts) : null;
                if (ok) foreach (var p in sm) if (PlazaD((int)p[0], (int)p[1]) < 1.3) { ok = false; break; }   // its bends stay off the plaza too
                if (ok) { river.AddRange(sm); waterMemo = null; break; }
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
                if (mx - 56 < cx0 || mx + 56 > cx1 || my - 80 < cy0 || my + 30 > cy1) continue;
                if (ManorSpotDry(mx, my)) { manorX = mx; manorY = my; manorFound = true; }
            }
        // villages: near water, away from the plaza, the manor and each other
        // each village (building clump) has its own size: 0 small, 1 medium, 2 large, 3 xlarge, 4 xxlarge, 5 huge. Per size: houses,
        // spread, tries, and a half-gap; two villages keep apart by the sum of their half-gaps (medium+medium = the original 150x110).
        int[] hMin = { 3, 6, 12, 20, 30, 65 }, hRange = { 3, 6, 8, 10, 15, 36 }, hTries = { 120, 120, 400, 700, 1200, 5000 }, halfGX = { 60, 75, 105, 140, 175, 280 }, halfGY = { 45, 55, 75, 95, 120, 190 };
        double[] spX = { 60, 90, 140, 200, 260, 380 }, spY = { 40, 60, 90, 120, 160, 240 };
        string[] sizeNames = { "small", "medium", "large", "xlarge", "xxlarge", "huge" };
        string[] vsl = VillageSize.ToLower().Split(','); for (int k = 0; k < vsl.Length; k++) vsl[k] = vsl[k].Trim();
        if (VillageSeed != 0) r = new Random(VillageSeed);   // from here on (villages, houses, roads) the villages' own stream
        var vc = new List<int[]>(); int nv = 3 + r.Next(2);
        if (area != 1) nv = Math.Max(1, (int)NetRound(nv * area));   // a bigger canvas holds more villages
        if (vsl.Length > 1) nv = vsl.Length;   // a list names every village in turn
        else if (VillageAmount < 1) nv = Math.Max(1, (int)NetRound(nv * VillageAmount));   // fewer villages (settings VILLAGES)
        var vsz = new int[nv];
        for (int k = 0; k < nv; k++)
        {
            string s = vsl.Length > 1 ? vsl[k] : vsl[0];
            int si = Array.IndexOf(sizeNames, s);
            if (si < 0 && s != "mixed") throw new ArgumentException("VillageSize: unknown size '" + s + "' (small, medium, large, xlarge, xxlarge, huge, mixed)");
            // mixed: small..xlarge 22% each, xxlarge 8%, huge 4%. "medium" draws nothing (keeps old seeds)
            if (si < 0) { double u = r.NextDouble(); si = u < 0.88 ? (int)(u / 0.22) : u < 0.96 ? 4 : 5; }
            vsz[k] = si;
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
        // the old manor (court and six buildings) stands in the middle of every huge village (user choice); its houses
        // keep off it (InManorGrounds) and its road comes in at the court gate. (After the forest villages: those are
        // never huge.) A huge village whose middle is wet keeps no manor.
        villageManors.Clear();
        // forest villages (small or medium) in clearings deep in the woods: two to four (more on a bigger canvas, fewer
        // with VillageAmount; user choice: more of them), where the trees grow densest (the tree pass's density noise
        // at least 0.5), no water within 60 px, the usual gaps to the plaza, the manor and the other villages. Their own
        // random stream (from this map's layout), so the waterside villages and their houses stay as they were.
        {
            var rf = new Random(vc.Count * 7919 + manorX * 104729 + manorY * 15485863 + lakes.Count);
            int want = (int)NetRound((2 + rf.Next(3)) * Math.Max(1, area) * VillageAmount), got = 0;
            want = Math.Min(want, vc.Count - 1);   // always fewer forest villages than waterside ones (user choice)
            for (int tries = 0; tries < (int)(1500 * Math.Max(1, area)) && got < want; tries++)
            {
                int sz = rf.Next(2);
                int x = (cx0 + 40) + rf.Next(cx1 - cx0 - 80), y = (cy0 + 40) + rf.Next(cy1 - cy0 - 80);
                if (PlazaD(x, y) < 1.9) continue;
                if (Fbm(x * 0.018, y * 0.018, 21, 3) < 0.5) continue;   // deep in the woods
                bool wet = false;
                for (int rr = 0; rr <= 60 && !wet; rr += 15) for (int k = 0; k < 16 && !wet; k++) { double a = k * Math.PI / 8; if (WaterAt0(x + DCos(a) * rr, y + DSin(a) * rr)) wet = true; }
                if (wet) continue;
                if (x < cx0 + spX[sz] * 0.5 || x > cx1 - spX[sz] * 0.5 || y < cy0 + spY[sz] * 0.5 || y > cy1 - spY[sz] * 0.5) continue;
                bool far = Math.Abs(x - manorX) > 120 || Math.Abs(y - manorY) > 90;
                foreach (var v in vc) if (Math.Abs(v[0] - x) < halfGX[sz] + halfGX[v[2]] && Math.Abs(v[1] - y) < halfGY[sz] + halfGY[v[2]]) far = false;
                if (!far) continue;
                vc.Add(new[]{ x, y, sz }); got++;
        }
        }
        foreach (var v in vc)
        {
            if (v[2] != 5) continue;
            // the court needs dry ground (about 80 x 50 px); a huge village sits by the water, so its middle may be wet:
            // the nearest dry spot, ring by ring (8 px apart, 16 directions) out to 40% of its spread
            bool placed = false;
            for (int rr = 0; rr <= spX[5] * 0.4 && !placed; rr += 8)
                for (int k = 0; k < (rr == 0 ? 1 : 16) && !placed; k++)
                {
                    double a = k * Math.PI / 8;
                    int mx = v[0] + (int)NetRound(DCos(a) * rr), my = v[1] + (int)NetRound(DSin(a) * rr * 0.65);
                    bool dry = true;
                    for (int dy = -28; dy <= 36 && dry; dy += 8) for (int dx = -44; dx <= 44; dx += 8) if (WaterAt0(mx + dx, my + dy) || PlazaD(mx + dx, my + dy) < 1.3) { dry = false; break; }
                    if (!dry || Math.Abs(mx - manorX) < 120 && Math.Abs(my - manorY) < 120) continue;
                    villageManors.Add(new[]{ mx, my, v[0], v[1] }); placed = true;   // (the village it belongs to: its road target moves to the court gate)
                }
        }
        var genBsz = new List<int>();   // village size of each genB house (for clearing the road through big villages)
        var genBv = new List<int[]>();  // village (x, y, size) of each genB house (for facing)
        string[] names = { "buildings/cottage_front", "buildings/cottage_angled", "buildings/cottage_front", "buildings/warehouse", "buildings/cottage_front", "buildings/warehouse", "buildings/coastal_outbuilding" };   // (the sawmills are no longer used, user choice)
        foreach (var v in vc)
        {
            int sz = v[2], n = hMin[sz] + r.Next(hRange[sz]), placed = 0;
            for (int tries = 0; tries < hTries[sz] && placed < n; tries++)
            {
                // medium keeps its even spread; other sizes gather toward the centre (sum of two randoms), so a big village
                // reads as one dense place with thinner edges instead of houses strewn evenly over its whole area
                double ux = sz == 1 ? r.NextDouble() - 0.5 : (r.NextDouble() + r.NextDouble()) * 0.5 - 0.5;
                double uy = sz == 1 ? r.NextDouble() - 0.5 : (r.NextDouble() + r.NextDouble()) * 0.5 - 0.5;
                int x = v[0] + (int)(ux * spX[sz]), y = v[1] + (int)(uy * spY[sz]);
                if (WaterAt0(x, y) || WaterAt0(x - 7, y) || WaterAt0(x + 7, y) || WaterAt0(x, y - 12) || PlazaD(x, y) < 1.3) continue;
                // a house fully on the canvas (anchor = bottom centre, about x±13, y-16..y+5) and off the manor grounds
                if (sz != 1 && (x < cx0 + 13 || x > cx1 - 13 || y < cy0 + 16 || y > cy1 - 5)) continue;
                if (InManorGrounds(x, y)) continue;   // off the castle's and the village manors' grounds (every size: the castle is big)
                // houses may overlap only the way roofs allow (HousesOverlap); none heaped on another, so every
                // house still reads on its own (they used to only keep 17x13 px between anchors and stacked into each other)
                string nm = names[r.Next(names.Length)];
                bool clash = false; foreach (var b in genB) if (HousesOverlap(nm, x, y, (string)b[0], (int)b[2], (int)b[3])) { clash = true; break; }
                if (clash) continue;   // (the cheap test first; both must pass, so the order changes nothing)
                if (HouseNearWater(nm, x, y, HouseShoreGap)) continue;   // a little shore between a house and the water
                int ang = nm.Contains("angled") ? (r.NextDouble() < 0.5 ? 45 : 315) : 0;
                genB.Add(new object[]{ nm, ang, x, y }); genBsz.Add(sz); genBv.Add(v); placed++;
            }
        }
        // special buildings, with their own Random (the houses above and everything after keep their random numbers):
        // a village gets an inn, a smithy and a chapel by its size (small: maybe one; medium 1, large 2, xlarge+ 3, huge 4),
        // each one of its family's four designs, near the village centre; a village by the water also gets a boathouse
        // on the shore (its jetty reaches over the water, so it skips the shore gap). They follow every house rule.
        // first, new designs among the ordinary houses (own Random: the houses stay where they are): about a quarter of
        // them takes an inn or smithy design, a house by the water may take a boathouse; only where the new picture
        // still keeps every house rule. They stay homes (group house); the chapels stay landmarks only.
        var rh = new Random(NoiseSalt * 13 + 7);
        for (int i = 0; i < genB.Count; i++)
        {
            if (rh.NextDouble() >= 0.25) continue;
            int x = (int)genB[i][2], y = (int)genB[i][3];
            bool byWater = false;
            for (int k = 0; k < 16 && !byWater; k++) { double a = k * Math.PI / 8; if (WaterAt0(x + DCos(a) * 16, y + DSin(a) * 10)) byWater = true; }
            int famPick = byWater && rh.NextDouble() < 0.5 ? 3 : rh.Next(2);   // 0 inn, 1 smithy, 3 boathouse
            string nm = SpecialFamilies[famPick][rh.Next(4)];
            bool clash = false;
            for (int j = 0; j < genB.Count && !clash; j++) if (j != i && HousesOverlap(nm, x, y, (string)genB[j][0], (int)genB[j][2], (int)genB[j][3])) clash = true;
            if (clash || (famPick != 3 && HouseNearWater(nm, x, y, HouseShoreGap))) continue;
            genB[i][0] = nm;
        }
        var rs = new Random(NoiseSalt * 7 + 31);
        foreach (var v in vc)
        {
            // which (user choice: every village from medium up has an inn, the bigger the more): small maybe one of the
            // three; medium an inn; large 2 inns and a smithy or chapel; xlarge 2 inns, a smithy and a chapel; xxlarge 3
            // inns and both; huge 4 inns and both. The inns go first, so a crowded village still gets its inn.
            int sz = v[2];
            var fams = new List<int>();
            if (sz == 0) { if (rs.NextDouble() < 0.4) fams.Add(rs.Next(3)); }
            else
            {
                int inns = sz == 1 ? 1 : sz == 2 ? 2 : sz == 3 ? 2 : sz == 4 ? 3 : 4;
                for (int k = 0; k < inns; k++) fams.Add(0);
                if (sz == 2) fams.Add(1 + rs.Next(2));
                else if (sz >= 3) { fams.Add(1); fams.Add(2); }
            }
            foreach (int fam in fams)
            {
                string nm = SpecialFamilies[fam][rs.Next(4)];
                bool put = false;
                for (int tries = 0; tries < 300 && !put; tries++)
                {
                    double spread = 0.8 + tries / 300.0 * 0.6;   // (out a little further as the tries go: the middle may be full)
                    int x = v[0] + (int)((rs.NextDouble() - 0.5) * spX[sz] * spread), y = v[1] + (int)((rs.NextDouble() - 0.5) * spY[sz] * spread);
                    if (WaterAt0(x, y) || WaterAt0(x - 7, y) || WaterAt0(x + 7, y) || WaterAt0(x, y - 12) || PlazaD(x, y) < 1.3) continue;
                    if (x < cx0 + 16 || x > cx1 - 16 || y < cy0 + 24 || y > cy1 - 8 || InManorGrounds(x, y)) continue;
                    bool clash = false; foreach (var b in genB) if (HousesOverlap(nm, x, y, (string)b[0], (int)b[2], (int)b[3])) { clash = true; break; }
                    if (clash || HouseNearWater(nm, x, y, HouseShoreGap)) continue;
                    genB.Add(new object[]{ nm, 0, x, y, true }); genBsz.Add(sz); genBv.Add(v); put = true;   // true: a landmark (layer group special)
                }
                // an inn with no room of its own: one of the village's houses becomes it (the nearest the middle where an
                // inn design keeps every house rule), so every village from medium up has its inns
                if (put || fam != 0) continue;
                var order = new List<int>();
                for (int j = 0; j < genB.Count; j++) if (genBv[j] == v && genB[j].Length == 4) order.Add(j);
                // nearest the middle first, ties by list order (an insertion sort: no List.Sort in the core)
                for (int a = 1; a < order.Count; a++)
                {
                    int j0 = order[a], dj = DistSq0(genB[j0], v), b = a - 1;
                    while (b >= 0 && DistSq0(genB[order[b]], v) > dj) { order[b + 1] = order[b]; b--; }
                    order[b + 1] = j0;
                }
                foreach (int j in order)
                {
                    int x = (int)genB[j][2], y = (int)genB[j][3];
                    for (int d = 0; d < 4 && !put; d++)
                    {
                        string inn = SpecialFamilies[0][d];
                        bool clash = false; for (int k = 0; k < genB.Count && !clash; k++) if (k != j && HousesOverlap(inn, x, y, (string)genB[k][0], (int)genB[k][2], (int)genB[k][3])) clash = true;
                        if (clash || HouseNearWater(inn, x, y, HouseShoreGap)) continue;
                        genB[j] = new object[]{ inn, 0, x, y, true }; put = true;
                    }
                    if (put) break;
                }
            }
            // a boathouse where the village meets the water: dry foot, water a few px in front of it
            bool wetNear = false;
            for (int rr = 20; rr <= 80 && !wetNear; rr += 15) for (int k = 0; k < 16 && !wetNear; k++) { double a = k * Math.PI / 8; if (WaterAt0(v[0] + DCos(a) * rr, v[1] + DSin(a) * rr)) wetNear = true; }
            if (!wetNear) continue;
            string bn = SpecialFamilies[3][rs.Next(4)];
            for (int tries = 0; tries < 400; tries++)
            {
                int x = v[0] + (int)((rs.NextDouble() - 0.5) * (spX[sz] + 60)), y = v[1] + (int)((rs.NextDouble() - 0.5) * (spY[sz] + 40));
                if (WaterAt0(x, y) || WaterAt0(x - 5, y) || WaterAt0(x + 5, y) || WaterAt0(x, y - 10) || PlazaD(x, y) < 1.3) continue;
                if (x < cx0 + 16 || x > cx1 - 16 || y < cy0 + 24 || y > cy1 - 8 || InManorGrounds(x, y)) continue;
                bool shore = false;
                for (int k = 0; k < 16 && !shore; k++) { double a = k * Math.PI / 8; if (WaterAt0(x + DCos(a) * 12, y + DSin(a) * 8)) shore = true; }
                if (!shore) continue;
                bool clash = false; foreach (var b in genB) if (HousesOverlap(bn, x, y, (string)b[0], (int)b[2], (int)b[3])) { clash = true; break; }
                if (clash) continue;
                genB.Add(new object[]{ bn, 0, x, y, true }); genBsz.Add(sz); genBv.Add(v); break;
            }
        }
        // mines (user choice): a mine entrance per map, one more for every 6 villages, on dry ground away from the
        // villages, the water, the plaza and the manor grounds, with a road to its door (a road target below). Own Random:
        // nothing placed above moves. It keeps its front view (no facing) and its place (no road move): the roads stop
        // short of it like the manor's. Layer group "mine": the miners work there (Unity walkers).
        var rmn = new Random(NoiseSalt * 19 + 5); int mineN = 1 + vc.Count / 6;
        for (int m = 0; m < mineN; m++)
            for (int tries = 0; tries < 400; tries++)
            {
                int x = cx0 + 30 + (int)(rmn.NextDouble() * (cx1 - cx0 - 60)), y = cy0 + 40 + (int)(rmn.NextDouble() * (cy1 - cy0 - 60));
                bool wetAround = false;
                for (int k = 0; k < 16 && !wetAround; k++) { double a = k * Math.PI / 8; if (WaterAt0(x + DCos(a) * 26, y + DSin(a) * 18) || WaterAt0(x + DCos(a) * 12, y + DSin(a) * 8)) wetAround = true; }
                if (wetAround || WaterAt0(x, y) || PlazaD(x, y) < 1.6) continue;
                // deep in the forest (user choice): where the trees grow densest (the same noise fields as the tree pass), never in a clearing
                if (Fbm(x * 0.018, y * 0.018, 21, 3) < 0.6 || Fbm(x * 0.04, y * 0.04, 23, 2) < 0.36) continue;
                if ((Math.Abs(x - manorX) < 80 && y > manorY - 100 && y < manorY + 90) || InManorGrounds(x, y)) continue;
                bool near = false;
                foreach (var v in vc) { double dx = (x - v[0]) / (spX[v[2]] * 0.5 + 45.0), dy = (y - v[1]) / (spY[v[2]] * 0.5 + 35.0); if (dx * dx + dy * dy < 1) { near = true; break; } }
                foreach (var mp in minesAt) if (Math.Abs(x - mp[0]) < 150 && Math.Abs(y - mp[1]) < 120) near = true;
                if (near) continue;
                bool clash = false; foreach (var b in genB) if (HousesOverlap(MineName, x, y, (string)b[0], (int)b[2], (int)b[3])) { clash = true; break; }
                if (clash) continue;
                genB.Add(new object[]{ MineName, 0, x, y, true }); genBsz.Add(1); genBv.Add(vc.Count > 0 ? vc[0] : new[]{ x, y, 1 });
                minesAt.Add(new[]{ x, y + 10 }); break;   // its door (roads keep away from it)
            }
        // paths: every place (the manor gate when there is a plaza, each village) joins the road network by its cheapest
        // road (RgSearch), the place nearest the network first. The network starts as the plaza ring (or the manor gate)
        // and grows with every road, so roads meet with a T instead of running side by side.
        RoadGridInit(cx0, cx1, cy0, cy1);
        if (Plaza) { for (int i = 0; i < rgW * rgH; i++) { double pd = PlazaD((int)RgX(i), (int)RgY(i)); if (pd >= 0.95 && pd < 1.12 && !rgWater[i]) rgGoal[i] = true; } }
        else { for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) { int c = RgCell(manorX + dx * RG, manorY + 26 + dy * RG); if (c >= 0 && !rgWater[c]) { rgGoal[c] = true; rgBlock[c] = false; } } }
        var via = new List<int>();
        var targets = new List<int[]>(); if (Plaza) targets.Add(new[]{ manorX, manorY + 26 });
        foreach (var v in vc)
        {
            int[] man = null; foreach (var vm in villageManors) if (vm[2] == v[0] && vm[3] == v[1]) man = vm;
            targets.Add(man != null ? new[]{ man[0], man[1] + 26, v[2] } : v);   // a village manor: its road comes to the court gate
        }
        // (no road to a mine: it stands deep in the forest, user choice; the miners walk to it over land)
        // a huge village gets several streets: three more points out toward its edge (38% of its spread, 120 degrees
        // apart, turned by a hash of its centre) join the network too, so roads run into it from several sides
        foreach (var v in vc)
        {
            if (v[2] != 5) continue;
            double a0 = Hash(v[0], v[1], 77) * 2 * Math.PI;
            for (int k = 0; k < 3; k++)
            {
                double a = a0 + k * 2 * Math.PI / 3;
                targets.Add(new[]{ v[0] + (int)NetRound(DCos(a) * spX[5] * 0.38), v[1] + (int)NetRound(DSin(a) * spY[5] * 0.38) });
            }
        }
        var nodes = new List<double[]>(); if (!Plaza) nodes.Add(new double[]{ manorX, manorY + 26 });
        var todo = new List<int[]>(targets);
        // one place joins the road network by its cheapest road (none if water cuts it off)
        Func<int[], bool> Join = t =>
        {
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
            // the cheapest road from this place to the network (see RoadGridInit / RgSearch); none if water cuts it off
            int src = RgCell(t[0], t[1]);
            if (src < 0 || rgWater[src] || (rgBlock[src] && !rgGoal[src]))
            {
                int bestC = -1; double bestD2 = 1e18;
                for (int dy = -6; dy <= 6; dy++) for (int dx = -6; dx <= 6; dx++)
                {
                    int c = RgCell(t[0] + dx * RG, t[1] + dy * RG); if (c < 0 || rgWater[c] || (rgBlock[c] && !rgGoal[c])) continue;
                    double d2 = dx * dx + dy * dy; if (d2 < bestD2) { bestD2 = d2; bestC = c; }
                }
                src = bestC;
            }
            if (src < 0) return false;
            var cells = RgSearch(src, via);
            if (cells == null) return false;
            // where it meets the network: the nearest point of a road, else the plaza ring or the manor gate
            int gc = cells[cells.Count - 1]; double gx0 = RgX(gc), gy0 = RgY(gc), jx = gx0, jy = gy0, bestJ = 1e18;
            foreach (var p in paths) { double tt; double d = SegDist(gx0, gy0, p[0], p[1], p[2], p[3], out tt); if (d < bestJ) { bestJ = d; jx = p[0] + (p[2] - p[0]) * tt; jy = p[1] + (p[3] - p[1]) * tt; } }
            if (bestJ > 8)
            {
                if (Plaza && PlazaD((int)gx0, (int)gy0) < 1.3) { double ang0 = DAtan2((gy0 - 140) / 100.0, (gx0 - 320) / 212.0); jx = 320 + DCos(ang0) * 212 * 0.92; jy = 140 + DSin(ang0) * 100 * 0.92; }
                else { jx = manorX; jy = manorY + 26; }
            }
            var newBridges = new List<double[]>();
            var line = RgShape(cells, via, t[0], t[1], jx, jy, newBridges);
            nodes.Add(new double[]{ t[0], t[1] });
            for (int k = 0; k + 1 < line.Count; k++) paths.Add(new[]{ line[k][0], line[k][1], line[k + 1][0], line[k + 1][1], 5.0 });
            foreach (var b in newBridges) bridges.Add(new[]{ b[0], b[1], b[2], b[3], 7.0 });
            // the new road is network now: later places may join it anywhere on land
            for (int k = 0; k + 1 < line.Count; k++)
            {
                double ax = line[k][0], ay = line[k][1], bx = line[k + 1][0], by = line[k + 1][1], len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
                for (double s = 0; s <= len; s += 2)
                {
                    int c = RgCell(ax + (bx - ax) * s / Math.Max(len, 1e-9), ay + (by - ay) * s / Math.Max(len, 1e-9));
                    if (c >= 0 && !rgWater[c] && !rgBlock[c]) rgGoal[c] = true;
                }
            }
            return true;
        };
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
            var tj = todo[bi]; todo.RemoveAt(bi);
            Join(tj);
        }
        // facing, first match wins: a house within WaterFaceDist of the water looks out over the nearest water; else a house near
        // a road turns its front to the nearest point of that road; else it faces its village centre.
        // Snapped to the pack's 8 angles (0 = front toward the camera/down, 90 = right, 180 = away, 270 = left).
        for (int i = 0; i < genB.Count; i++) if ((string)genB[i][0] != MineName) genB[i][1] = HouseFacing((int)genB[i][2], (int)genB[i][3], genBv[i]);   // a mine keeps its front view
        // no building on a road: roads are laid out after the houses, so a house whose picture at its angle (with its
        // outline ring) would touch a road, its worn edge or a bridge moves to the nearest free spot beside it (rings of
        // 4..32 px, 16 directions, in a fixed order), where it passes every placement rule again and turns to face from
        // there. A house with no such spot gives way. The road reads as the village street, the village keeps its houses.
        Action MoveOffRoads = () =>
        {
            for (int i = genB.Count - 1; i >= 0; i--)
            {
                string nm = (string)genB[i][0]; int x0 = (int)genB[i][2], y0 = (int)genB[i][3], sz = genBsz[i];
                if (nm == MineName) continue;   // the road comes to the mine's door: it stays, the road stops short (MarkNoRoad)
                if (!SpriteNearRoad(nm, (int)genB[i][1], x0, y0)) continue;
                bool moved = false;
                for (int rr = 4; rr <= 32 && !moved; rr += 4)
                    for (int k = 0; k < 16 && !moved; k++)
                    {
                        double a = k * Math.PI / 8;
                        int x = x0 + (int)NetRound(DCos(a) * rr), y = y0 + (int)NetRound(DSin(a) * rr);
                        if (WaterAt0(x, y) || WaterAt0(x - 7, y) || WaterAt0(x + 7, y) || WaterAt0(x, y - 12) || PlazaD(x, y) < 1.3) continue;
                        if (x < cx0 + 13 || x > cx1 - 13 || y < cy0 + 16 || y > cy1 - 5) continue;
                        if (InManorGrounds(x, y)) continue;
                        bool clash = false;
                        for (int j = 0; j < genB.Count && !clash; j++) if (j != i && HousesOverlap(nm, x, y, (string)genB[j][0], (int)genB[j][2], (int)genB[j][3])) clash = true;
                        if (clash || (SpecialFamily(nm) != 3 && HouseNearWater(nm, x, y, HouseShoreGap))) continue;   // a boathouse stays by the water
                        int ang = HouseFacing(x, y, genBv[i]);
                        if (SpriteNearRoad(nm, ang, x, y)) continue;
                        genB[i][1] = ang; genB[i][2] = x; genB[i][3] = y; moved = true;
                    }
                if (!moved) { genB.RemoveAt(i); genBsz.RemoveAt(i); genBv.RemoveAt(i); }
            }
        };
        MoveOffRoads();
        // no house cut off from the roads (user: a village on both banks of a river, the far bank's houses had no bridge
        // and their people could never come out): a house whose door no road reaches in a straight line over land
        // (RoadReach, as the walkers go) gets a road of its own to the network from just in front of it, the same cheapest
        // search with a bridge where it must, and the houses the new road touches move off it as before; one still cut
        // off then gives way. Maps with none keep every road and house.
        bool spurs = false;
        for (int i = 0; i < genB.Count; i++)
        {
            int hx = (int)genB[i][2], hy = (int)genB[i][3];
            if ((string)genB[i][0] == MineName || RoadReach(hx, hy + 2)) continue;
            int sc = -1; double sd = 1e18;
            for (int dy = -6; dy <= 6; dy++) for (int dx = -6; dx <= 6; dx++)
            {
                int c = RgCell(hx + dx * RG, hy + 10 + dy * RG); if (c < 0 || rgWater[c] || rgBlock[c] || rgGoal[c]) continue;
                double qx = RgX(c), qy = RgY(c), d2 = (qx - hx) * (qx - hx) + (qy - hy - 10) * (qy - hy - 10);
                if (d2 < sd && DryLine0(hx, hy + 2, qx, qy)) { sd = d2; sc = c; }
            }
            if (sc >= 0 && Join(new[]{ (int)RgX(sc), (int)RgY(sc) })) spurs = true;
        }
        if (spurs) MoveOffRoads();   // (only the houses the new roads touch move)
        for (int i = genB.Count - 1; i >= 0; i--)   // (still no road reached over land: it gives way)
            if ((string)genB[i][0] != MineName && !RoadReach((int)genB[i][2], (int)genB[i][3] + 2)) { genB.RemoveAt(i); genBsz.RemoveAt(i); genBv.RemoveAt(i); }
        // a ruined village (user choice: one whole dead village rather than ruins mixed into the living ones): on a map
        // with 3 villages or more, the small or medium village farthest from the castle; every building of it (houses and
        // its landmarks, not a mine) is drawn as a ruin: faded, roof holes, moss, boarded windows (no light), nobody lives
        // there (layer group ruin), the trees grow right up to it. No Random: nothing else changes.
        ruins.Clear(); ruinArea = null;
        if (vc.Count >= 3)
        {
            // the loneliest small or medium village (the farthest from its nearest living neighbour and from the castle,
            // user choice: a ruin lies far from the living villages)
            int[] dead = null; double far = -1;
            foreach (var v in vc)
            {
                if (v[2] > 1) continue;
                double near = (v[0] - manorX) * (double)(v[0] - manorX) + (v[1] - manorY) * (double)(v[1] - manorY);
                double keep = Math.Max(spX[v[2]], spY[v[2]]) * 0.8 + 50 + 120;   // never by the castle (user choice): its withered ring stays 120 px off
                if (near < keep * keep) continue;
                foreach (var o in vc) { if (o == v) continue; double d2 = (v[0] - o[0]) * (double)(v[0] - o[0]) + (v[1] - o[1]) * (double)(v[1] - o[1]); if (d2 < near) near = d2; }
                if (near > far) { far = near; dead = v; }
            }
            if (dead != null) ruinArea = new[]{ dead[0], dead[1], (int)(Math.Max(spX[dead[2]], spY[dead[2]]) * 0.8) + 50 };
            if (dead != null)
                for (int i = 0; i < genB.Count; i++)
                    if (genBv[i] == dead && (string)genB[i][0] != MineName) ruins.Add(new[]{ (int)genB[i][2], (int)genB[i][3] });
        }
        // which village each building belongs to (layer table column `village`, 1-based; the mines belong to none)
        villageCentres.Clear(); foreach (var v in vc) villageCentres.Add(new[]{ v[0], v[1], v[2] });
        for (int i = 0; i < genB.Count; i++)
        {
            if ((string)genB[i][0] == MineName) continue;
            int vi = vc.IndexOf(genBv[i]); if (vi < 0) continue;
            villageOfFoot[(((int)genB[i][3] + OY) / 2) * 100000 + ((int)genB[i][2] + OX) / 2] = vi + 1;
        }
        // street lamps on the village roads only (not the long roads between places): along every road segment inside a
        // village's area (an ellipse of 60% of its spread), about every 30 px, beside the road (half its width + 6 px),
        // alternating sides, turned toward the road. Each village has one lamp design. On land, off the plaza, the manor
        // court and the roads, clear of every house's floor. Own Random: nothing else changes. Off by default (StreetLamps).
        if (StreetLamps) foreach (var v in vc)
        {
            int sz = v[2]; string ln = LampNames[0];   // the timber post (user choice); the other designs stay in the pack
            double ex = spX[sz] * 0.75, ey = spY[sz] * 0.75; int maxN = 4 + 3 * sz, got = 0, side = 0;
            foreach (var p in paths)
            {
                if (got >= maxN) break;
                double dx = p[2] - p[0], dy = p[3] - p[1], len = Math.Sqrt(dx * dx + dy * dy); if (len < 1) continue;
                double nx = -dy / len, ny = dx / len;
                for (double s = 0; s <= len && got < maxN; s += 4)
                {
                    double qx = p[0] + dx * s / len, qy = p[1] + dy * s / len;
                    double ux = (qx - v[0]) / ex, uy = (qy - v[1]) / ey; if (ux * ux + uy * uy > 1) continue;
                    bool near = false;
                    foreach (var l in lamps) { double ddx = (double)(int)l[2] - qx, ddy = (double)(int)l[3] - qy; if (ddx * ddx + ddy * ddy < 30 * 30) { near = true; break; } }
                    if (near) continue;
                    for (int t2 = 0; t2 < 8; t2++)   // this side, else the other one; a little farther out each time
                    {
                        double sg = ((side + t2) & 1) == 0 ? 1 : -1, off = p[4] * 0.5 + 5 + (t2 / 2) * 3;
                        int x = (int)NetRound(qx + nx * off * sg), y = (int)NetRound(qy + ny * off * sg);
                        if (WaterAt0(x, y) || WaterAt0(x - 3, y) || WaterAt0(x + 3, y) || PlazaD(x, y) < 1.15) continue;
                        if (x < cx0 + 4 || x > cx1 - 4 || y < cy0 + 30 || y > cy1 - 4 || (Math.Abs(x - manorX) <= 56 && y > manorY - 80 && y < manorY + 30) || InManorGrounds(x, y)) continue;
                        if (LampNearHouse(ln, x, y, genB) || SpriteNearRoad(ln, 0, x, y)) continue;
                        // turned toward the road, but never edge-on (side views are a single pixel wide): 90 -> 45, 270 -> 315
                        int ang = FacingAngle(qx - x, qy - y); if (ang == 90) ang = 45; else if (ang == 270) ang = 315;
                        if (SpriteNearRoad(ln, ang, x, y)) continue;
                        lamps.Add(new object[]{ ln, ang, x, y }); got++; side++; break;
                    }
                }
            }
        }
    }
    // which way a house at (x, y) faces: the nearest water within WaterFaceDist, else the nearest road point within 45 px,
    // else its village centre, snapped to the pack's 8 angles
    static int HouseFacing(int x, int y, int[] village)
    {
        double hx = x, hy = y - 6, bd = 1e9, tx = 0, ty = 0;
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
            if (bd > 45) { tx = village[0]; ty = village[1]; }
        }
        double fx = tx - hx, fy = ty - hy;
        return (fx * fx + fy * fy < 4) ? 0 : FacingAngle(fx, fy);
    }
    // a lamp's picture (its box) within 2 px of any building's picture box: in front of a wall or under a roof it melts
    // into the house, so it keeps clear of them
    static bool LampNearHouse(string lamp, int x, int y, List<object[]> blds)
    {
        int lw, lu, ld; HouseBox(lamp, out lw, out lu, out ld);
        foreach (var b in blds)
        {
            int hw, up, down; HouseBox((string)b[0], out hw, out up, out down); int bx = (int)b[2], by = (int)b[3];
            int gx = Math.Max(0, Math.Max((bx - hw) - (x + lw), (x - lw) - (bx + hw))), gy = Math.Max(0, Math.Max((by - up) - (y + ld), (y - lu) - (by + down)));
            if (gx < 2 && gy < 2) return true;
        }
        return false;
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
    // Map size limits: up to 4x the default canvas (3520 x 3600). The 3x previews (lake_map_3x / lake_map_sharp_3x) are
    // written up to 2x only: at 4x one would be 10560 x 10800 px (about 450 MB in memory) for a picture nobody opens.
    public const int MaxMapW = 3520, MaxMapH = 3600;
    static bool Has3xPreviews { get { return MapW <= 1760 && MapH <= 1800; } }
    static void ResetState()
    {
        MapW = Math.Min(MaxMapW, Math.Max(640, MapW + (MapW & 1))); MapH = Math.Min(MaxMapH, Math.Max(360, MapH + (MapH & 1)));   // even, 640x360 .. 3520x3600
        W = MapW; H = MapH; OX = (MapW - 640) / 2; OY = (MapH - 360) / 2; downsampled = false;
        px = new int[W * H]; kind = new byte[W * H]; wdist = new float[W * H];
        // the object masks are first used after Downsample, which makes them at native size: none at core size (a 4x
        // map saved 150 MB here)
        stamped = new bool[0]; sunShadow = new bool[0]; treeMask = new bool[0]; owner = new int[0]; ringMask = new bool[0];
        sunless = null; lightI = null; master = null; curOwner = 0; curObj = 0; objId = new int[0]; roadEdge = new bool[0]; bridgePx = new bool[0]; roadPut = false; bridgeRefl.Clear(); objInfos.Clear(); clumpBack = new double[1]; Variant = 0;
        lakes.Clear(); river.Clear(); river2.Clear(); paths.Clear(); bridges.Clear(); genB.Clear(); waterMemo = null;
        manorX = 85; manorY = 84;
        rgWater = null; rgBlock = null; rgGoal = null; rgDist = null; rgBridges = null; rgCost = null; rgPrev = null; rgPrevBr = null; rgDone = null;   // road grid (random layout)
        packColors.Clear(); bRects.Clear(); spriteCols.Clear(); spriteColOrder.Clear(); bldCols.Clear(); darkCache.Clear();
        windows.Clear(); windowAng.Clear(); windowObj.Clear(); lamps.Clear(); lampLight.Clear(); lampLightObj.Clear(); lampCols.Clear(); castleCols.Clear(); specialFamilies = 0; specialFeet.Clear(); minesAt.Clear(); villageManors.Clear(); ruins.Clear(); ruinFeet.Clear(); stampRuin = false; ruinArea = null; villageOfFoot.Clear(); villageCentres.Clear();
        for (int i = 0; i < Trees.Length; i++) Array.Copy(TreesStart[i], Trees[i], Trees[i].Length);
        Array.Copy(RoofStart, Roof, Roof.Length);
        if (sprCacheDir != PackDir) { sprCache.Clear(); autoBox.Clear(); sprCacheDir = PackDir; }   // sprites only change with the pack
        windowTables.Clear(); windowFaceMaps.Clear(); wallWindows.Clear(); hiddenAuto.Clear(); windowFacingFix = null; hiddenFix = null;   // the window facings: the pack's file read again
    }

    // Let go of a build's big per-pixel arrays and lists once its files are written, so a host that builds many maps
    // (Unity Editor, a game) holds nothing between builds: a 2x map keeps tens of MB otherwise. ResetState makes them
    // again for the next Build. The pack sprite cache stays (it only changes with the pack).
    public static void ReleaseState()
    {
        LastCompose = null;   // (a host takes it before this)
        px = new int[0]; kind = new byte[0]; wdist = new float[0]; stamped = new bool[0]; sunShadow = new bool[0]; treeMask = new bool[0];
        owner = new int[0]; objId = new int[0]; roadEdge = new bool[0]; bridgePx = new bool[0]; ringMask = new bool[0]; sunless = null; lightI = null; master = null;
        objInfos.Clear(); bridgeRefl.Clear(); lakes.Clear(); river.Clear(); river2.Clear(); paths.Clear(); bridges.Clear(); genB.Clear();
        rgWater = null; rgBlock = null; rgGoal = null; rgDist = null; rgBridges = null; rgCost = null; rgPrev = null; rgPrevBr = null; rgDone = null; waterMemo = null;
        packColors.Clear(); bRects.Clear(); spriteCols.Clear(); spriteColOrder.Clear(); bldCols.Clear(); darkCache.Clear();
        windows.Clear(); windowAng.Clear(); windowObj.Clear(); lamps.Clear(); lampLight.Clear(); lampLightObj.Clear(); lampCols.Clear(); castleCols.Clear(); specialFamilies = 0; specialFeet.Clear(); minesAt.Clear(); villageManors.Clear(); ruins.Clear(); ruinFeet.Clear(); stampRuin = false; ruinArea = null; villageOfFoot.Clear(); villageCentres.Clear();
    }

    // optional: told the name of each pipeline step as it ends (a host can measure time or memory per step)
    public static Action<string> OnStage;
    static void Stage(string name) { var h = OnStage; if (h != null) h(name); }

    // A host that runs Build on a worker thread can make the build's big arrays first on its own thread (Unity: the
    // worker growing the managed heap at the start stalled the main thread's frame for most of a second on a 4x map).
    // Build then starts from that state instead of resetting again; it is the same state either way.
    static bool prepared;
    public static void Prepare() { ResetState(); prepared = true; }

    public static string Build(string outDir, int seed)
    {
        if (!prepared) ResetState();
        prepared = false; Stage("reset");
        rnd = new Random(seed);
        // muted overcast palette (desaturate every palette once, so all pixels stay on one fixed palette)
        Func<int, int> desat = c0 => { int l = (R(c0) * 30 + G(c0) * 59 + B(c0) * 11) / 100; return Mix(c0, unchecked((int)0xFF000000) | (l << 16) | (l << 8) | l, 0.2); };
        foreach (var t in Trees) for (int k = 0; k < t.Length; k++) t[k] = desat(t[k]);
        for (int k = 0; k < Roof.Length; k++) Roof[k] = desat(Roof[k]);
        BuildMaster();
        lakes.Clear(); river.Clear(); paths.Clear(); bridges.Clear(); waterMemo = null;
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
        paths.Add(new double[]{ 85, 108, 170, 110, 5 });   // from the castle gate (was the manor court, inside the castle now)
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
        Stage("layout");
        // the buildings, known before the terrain: roads stop under the ones that stay where they are (the manor's, and
        // every house of the hand-made map); the random layout's own houses already gave way to the roads (GenLayout)
        int mX = manorX, mY = manorY;
        var blds = new List<object[]>();
        Action<string, int, int, int> AddB = (n, a, x, y) => blds.Add(new object[]{ n, a, x, y });
        // the castle: its back (keep and inner walls) and its front wall, two objects so walkers in the court pass between
        AddB(CastleBack, 0, mX, mY - 4); AddB(CastleFront, 0, mX, mY + 20);
        // the old manor in every huge village: its court (drawn with the objects below) and its six buildings, landmarks
        int manorFrom = blds.Count;
        foreach (var vm in villageManors)
        {
            int vx = vm[0], vy = vm[1];
            AddB("buildings/island_tower", 0, vx - 27, vy - 14); AddB("buildings/island_tower", 0, vx + 27, vy - 14);
            AddB("buildings/warehouse", 0, vx, vy - 8);
            AddB("buildings/central_keep", 0, vx, vy + 14);
            AddB("buildings/island_tower", 0, vx - 27, vy + 20); AddB("buildings/island_tower", 0, vx + 27, vy + 20);
        }
        for (int k = manorFrom; k < blds.Count; k++) blds[k] = new object[]{ blds[k][0], blds[k][1], blds[k][2], blds[k][3], true };   // landmarks (layer group special)
        for (int k = manorFrom, m = 0; k < blds.Count; k++, m = (k - manorFrom) / 6)   // the old manor's six buildings belong to its village
        {
            var vm = villageManors[m]; int vi = -1;
            for (int q = 0; q < villageCentres.Count; q++) if (villageCentres[q][0] == vm[2] && villageCentres[q][1] == vm[3]) { vi = q; break; }
            if (vi >= 0) villageOfFoot[(((int)blds[k][3] + OY) / 2) * 100000 + ((int)blds[k][2] + OX) / 2] = vi + 1;
        }
        int fixedCount = blds.Count;   // the castle's and the village manors': they stay, the road stops at them
        if (RandomLayout)
        {
            foreach (var g in genB) blds.Add(g);
            // the houses outside the manor gate give way to a road like the village houses
            Action<string, int, int, int> Gate = (n, a, x, y) => { if (!SpriteNearRoad(n, a, x, y)) { AddB(n, a, x, y); villageOfFoot[((y + OY) / 2) * 100000 + (x + OX) / 2] = -1; } };   // (-1: they belong to the castle)
            Gate("buildings/cottage_front", 0, mX - 20, mY + 44); Gate("buildings/cottage_angled", 45, mX + 6, mY + 50); Gate("buildings/warehouse", 0, mX + 30, mY + 44);
            // the street lamps (GenLayout): drawn like the buildings, and the trees keep a little room around them
            for (int li = lamps.Count - 1; li >= 0; li--)   // (the gate houses came after the lamps were placed)
            {
                var l = lamps[li];
                if (LampNearHouse((string)l[0], (int)l[2], (int)l[3], blds)) lamps.RemoveAt(li);
            }
            foreach (var l in lamps) blds.Add(l);
        }
        else
        {
            AddB("buildings/cottage_front", 0, 52, 128); AddB("buildings/cottage_angled", 315, 76, 134); AddB("buildings/warehouse", 0, 96, 142);
            AddB("buildings/cottage_front", 0, 30, 140); AddB("buildings/cottage_angled", 45, 56, 152); AddB("buildings/cottage_front", 0, 80, 158);
            // lakeside village (bottom-left): tight cluster along the path down to the shore
            int[][] vil = { new[]{ 118, 286 }, new[]{ 132, 298 }, new[]{ 150, 290 }, new[]{ 168, 300 }, new[]{ 144, 272 }, new[]{ 162, 262 }, new[]{ 180, 276 }, new[]{ 196, 292 }, new[]{ 186, 256 }, new[]{ 210, 268 }, new[]{ 104, 300 }, new[]{ 224, 290 } };
            string[] vn = { "buildings/cottage_front", "buildings/cottage_angled", "buildings/cottage_front", "buildings/warehouse", "buildings/cottage_front", "buildings/cottage_angled", "buildings/warehouse", "buildings/cottage_front", "buildings/cottage_front", "buildings/cottage_angled", "buildings/coastal_outbuilding", "buildings/cottage_front" };
            for (int k = 0; k < vil.Length; k++) AddB(vn[k], (k % 4 == 1) ? 315 : 0, vil[k][0], vil[k][1]);
            AddB("buildings/island_tower", 0, 578, 48); AddB("buildings/coastal_outbuilding", 0, 594, 52);
            AddB("buildings/cottage_front", 0, 598, 262); AddB("buildings/warehouse", 45, 620, 248); AddB("buildings/cottage_angled", 0, 588, 300); AddB("buildings/cottage_front", 0, 612, 292);
            // hamlets in the extended area
            int[][] north = { new[]{ 340, -110 }, new[]{ 362, -100 }, new[]{ 384, -112 }, new[]{ 318, -96 }, new[]{ 404, -96 } };
            foreach (var v in north) AddB(Hash(v[0], v[1], 3) < 0.5 ? "buildings/cottage_front" : "buildings/cottage_angled", 0, v[0], v[1]);
            AddB("buildings/island_tower", 0, 455, -120);
            int[][] southE = { new[]{ 430, 452 }, new[]{ 452, 462 }, new[]{ 476, 450 }, new[]{ 444, 476 }, new[]{ 470, 480 }, new[]{ 498, 468 } };
            foreach (var v in southE) AddB(Hash(v[0], v[1], 4) < 0.6 ? "buildings/cottage_front" : "buildings/warehouse", 0, v[0], v[1]);
            AddB("buildings/warehouse", 0, 520, 448);
            int[][] west = { new[]{ -70, 160 }, new[]{ -50, 172 }, new[]{ -88, 180 } };
            foreach (var v in west) AddB("buildings/cottage_front", 0, v[0], v[1]);
            AddB("buildings/coastal_outbuilding", 0, 700, 350); AddB("buildings/cottage_angled", 45, 724, 330);
            fixedCount = blds.Count;   // the hand-made map keeps every house: its roads stop at them
        }
        var noRoad = new bool[W * H];
        for (int k = 0; k < fixedCount; k++) MarkNoRoad(noRoad, (string)blds[k][0], (int)blds[k][1], (int)blds[k][2], (int)blds[k][3]);
        for (int k = fixedCount; k < blds.Count; k++) if ((string)blds[k][0] == MineName) MarkNoRoad(noRoad, MineName, (int)blds[k][1], (int)blds[k][2], (int)blds[k][3]);
        // 1. kinds
        // the path segments near each 16x16 px cell, in list order: a pixel tests only those (any other segment fails the
        // box reject below anyway), so the first match and the result are the same, with a fraction of the work (a 4x map
        // has thousands of short curve segments)
        const int PC = 16; int pcw = W / PC + 1, pch = H / PC + 1; var pathCells = new List<double[]>[pcw * pch];
        foreach (var p in paths)
        {
            double mg = p[4] * 0.5 + 1;
            int x0 = Math.Max(0, (int)Math.Floor(Math.Min(p[0], p[2]) - mg + OX) - 1) / PC, x1 = Math.Min(W - 1, (int)Math.Ceiling(Math.Max(p[0], p[2]) + mg + OX) + 1) / PC;
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(p[1], p[3]) - mg + OY) - 1) / PC, y1 = Math.Min(H - 1, (int)Math.Ceiling(Math.Max(p[1], p[3]) + mg + OY) + 1) / PC;
            for (int cy = y0; cy <= y1; cy++) for (int cx = x0; cx <= x1; cx++)
            {
                int ci = cy * pcw + cx; if (pathCells[ci] == null) pathCells[ci] = new List<double[]>(); pathCells[ci].Add(p);
            }
        }
        var noPaths = new List<double[]>();
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int i = y * W + x; byte k = 0;
            int X = x - OX, Y = y - OY; if (WaterShape(X, Y)) k = 1;
            double pd = PlazaD(X, Y);
            if (pd < 1.0 + (Fbm(x * 0.08, y * 0.08, 5, 2) - 0.5) * 0.08) k = 2;
            else if (k == 0 && pd < 1.18) k = 4;
            if ((k == 0 || k == 4) && !noRoad[i])   // no road under a building that stays (the road ends at its wall)
                foreach (var p in pathCells[(y / PC) * pcw + x / PC] ?? noPaths)
                {
                    double mg = p[4] * 0.5 + 1;   // box reject: curved roads are many short segments
                    if (X < Math.Min(p[0], p[2]) - mg || X > Math.Max(p[0], p[2]) + mg || Y < Math.Min(p[1], p[3]) - mg || Y > Math.Max(p[1], p[3]) + mg) continue;
                    double t; double d = SegDist(X, Y, p[0], p[1], p[2], p[3], out t); if (d < p[4] * 0.5 + (Fbm(x * 0.2, y * 0.2, 9, 2) - 0.5) * 1.6) { k = 3; break; }
                }
            kind[i] = k;
        }
        // rule: no dot-like specks. Land bits in the water (and puddles in the land) smaller than a minimum area are removed,
        // and land that is too thin to read (narrower than MinLandWidth) is eroded away.
        Stage("kinds"); RemoveSpecks(); Stage("specks");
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
        Stage("paint");
        Quantize(); Stage("quantize"); Downsample(); Stage("downsample"); CleanOrphans();
        BlendEdges(); CleanOrphans(); PathEdges(); Stage("edges");
        // the ruined village's ground fades: dry through in its inner half, faded in the patches further out
        if (ruinArea != null)
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int i = y * W + x; if (kind[i] == 1) continue;
                if (!RuinNear(x * 2 - OX, y * 2 - OY)) continue;
                double rdx = x * 2 - OX - ruinArea[0], rdy = y * 2 - OY - ruinArea[1];
                bool core = Math.Sqrt(rdx * rdx + rdy * rdy) <= ruinArea[2] * 0.65;
                px[i] = core ? DryGround(px[i]) : Faded(px[i]); castleCols.Add(px[i]);   // kept: the palette would turn it green again
            }

        // 4. objects (y-sorted). Pack sprites keep their own colours; my own drawing uses the terrain palette.
        LastCompose = null;
        ComposeData cd = !KeepCompose ? null : new ComposeData { W = W, H = H, OX = OX, OY = OY, floor = (int[])px.Clone(), kind = (byte[])kind.Clone(),
            roadEdge = (bool[])roadEdge.Clone(), stamped = (bool[])stamped.Clone(), sunShadow = (bool[])sunShadow.Clone(), treeMask = (bool[])treeMask.Clone(), keepCols = new List<int>(castleCols) };
        var objs = new List<KeyValuePair<double, Action>>();
        FitBridgesToLand();   // planned on the raw water shape: stretch ends that ended up over water to the final shore
        foreach (var b in bridges) { var bb = b; objs.Add(new KeyValuePair<double, Action>(Math.Max(b[1], b[3]), () => { if (cd != null) cd.ops.Add(new ComposeOp { type = 1, b = (double[])bb.Clone() }); DrawBridge(bb); })); }
        // manor = the focal point: a compact walled castle cluster on the upper left, open ground around it
        foreach (var vm in villageManors) { int vx = vm[0], vy = vm[1]; objs.Add(new KeyValuePair<double, Action>(vy - 18, () => { if (cd != null) cd.ops.Add(new ComposeOp { type = 2, x0 = vx - 29, y0 = vy - 18, x1 = vx + 29, y1 = vy + 18 }); DrawCourt(vx - 29, vy - 18, vx + 29, vy + 18); })); }   // the old manors' courts (the castle has its own walls)
        foreach (var bd in blds)
        {
            var o = bd; bool ruin = IsRuin(o);
            objs.Add(new KeyValuePair<double, Action>((int)o[3], () => { if (cd != null) cd.ops.Add(new ComposeOp { type = 0, name = (string)o[0], angle = (int)o[1], x = (int)o[2], y = (int)o[3], ruin = ruin }); stampRuin = ruin; Stamp((string)o[0], (int)o[1], (int)o[2], (int)o[3], true); stampRuin = false; }));
            if (o.Length > 4 && (bool)o[4]) specialFeet.Add((((int)o[3] + OY) / 2) * 100000 + ((int)o[2] + OX) / 2);   // the landmarks, by their foot (native px)
            if (ruin) ruinFeet.Add((((int)o[3] + OY) / 2) * 100000 + ((int)o[2] + OX) / 2);
        }
        Func<double, double, bool> nearHouse = (x, y) => { foreach (var o in blds) { int bx2 = (int)o[2], by2 = (int)o[3]; if (Math.Abs(x - bx2) < 13 && y > by2 - 16 && y < by2 + 5) return true; } return false; };
        Func<double, double, bool> nearPath = (x, y) =>
        {
            foreach (var p in paths) { if (x < Math.Min(p[0], p[2]) - 5 || x > Math.Max(p[0], p[2]) + 5 || y < Math.Min(p[1], p[3]) - 5 || y > Math.Max(p[1], p[3]) + 5) continue; double t; if (SegDist(x, y, p[0], p[1], p[2], p[3], out t) < 4) return true; }
            foreach (var b in bridges) { double t; if (SegDist(x, y, b[0], b[1], b[2], b[3], out t) < 6) return true; }
            return false;
        };
        Func<double, double, bool> focalClear = (x, y) =>
        {
            if (x > mX - 58 && x < mX + 58 && y > mY - 78 && y < mY + 26) return true;   // the castle's ground
            foreach (var vm in villageManors) if (x > vm[0] - 35 && x < vm[0] + 35 && y > vm[1] - 24 && y < vm[1] + 24) return true;   // a village manor's court
            return false;
        };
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
        foreach (var pr in props) { var o = pr; int fx = (int)o[2], fy = (int)o[3]; if (fx < 0 || fy < 0 || fx >= 640 || fy >= 360 || kind[(fy / 2) * W + fx / 2] == 1) continue; objs.Add(new KeyValuePair<double, Action>(fy, () => Stamp((string)o[0], (int)o[1], fx, fy, ((string)o[0]).StartsWith("props", StringComparison.Ordinal)))); }

        // trees (trial 4 look): dense jittered grid with a density mask; species from the clustered autumn field
        var trees = new List<double[]>();
        // building boxes for the yard rule, worked out once (not per tree candidate)
        int nb0 = blds.Count; var yL = new int[nb0]; var yR = new int[nb0]; var yT = new int[nb0]; var yB = new int[nb0]; var yRuin = new bool[nb0];
        for (int q = 0; q < nb0; q++) yRuin[q] = IsRuin(blds[q]);   // an abandoned house keeps only a narrow yard: the trees grow close up to it
        for (int q = 0; q < nb0; q++) { int hw, up, down; HouseBox((string)blds[q][0], out hw, out up, out down); int bx = (int)blds[q][2], by = (int)blds[q][3]; yL[q] = bx - hw; yR[q] = bx + hw; yT[q] = by - up; yB[q] = by + down + ((string)blds[q][0] == MineName ? 30 : 0); }   // a mine keeps an open apron before its door (a crown in front would hide it)
        // With a village seed (the app's maps) every cell draws from its own place (Hash, from the map seed), not from the
        // running stream: the villages, roads and yards then only take the trees off their own ground, and every other
        // tree of the forest stays exactly where it was (user choice). Without one, the stream as always (old maps stay).
        bool cellRandom = VillageSeed != 0;
        for (int gy = -OY - 8; gy < MapH - OY + 8; gy += 8) for (int gx = -OX - 8; gx < MapW - OX + 8; gx += 8)
        {
            double x = gx + (cellRandom ? Hash(gx, gy, 301) : rnd.NextDouble()) * 8, y = gy + (cellRandom ? Hash(gx, gy, 302) : rnd.NextDouble()) * 8;
            double chance = cellRandom ? Hash(gx, gy, 303) : -1;   // (the stream draws it only when it gets that far)
            int xi = ((int)x + OX) / 2, yi = ((int)y + OY) / 2; if (xi < 0 || yi < 0 || xi >= W || yi >= H) { if ((cellRandom ? chance : rnd.NextDouble()) < 0.6) trees.Add(new[]{ x, y }); continue; }
            int k = kind[yi * W + xi]; if (k == 1 || k == 2 || k == 3) continue;
            if (wdist[yi * W + xi] < 2.5) continue;
            double pd = PlazaD((int)x, (int)y);
            double dens = Fbm(x * 0.018, y * 0.018, 21, 3);
            double want = 0.05 + (dens - 0.42) * 2.6 + (Plaza ? Math.Min(0.55, (pd - 1.15) * 0.7) : 0.3);
            if (Fbm(x * 0.04, y * 0.04, 23, 2) < 0.36) want -= 0.7;
            if (k == 4) want -= 0.6;
            if (InField((int)x, (int)y) || nearPath(x, y) || focalClear(x, y)) continue;
            // houses keep a yard: no tree within 3 px of a building's box, and up to 18 px away the chance rises from 0
            // to full, so the trees thin out toward the houses instead of growing into them
            double hd = 1e9;
            for (int q = 0; q < nb0; q++)
            {
                double dx = Math.Max(0, Math.Max(yL[q] - x, x - yR[q])), dy = Math.Max(0, Math.Max(yT[q] - y, y - yB[q]));
                if (dx >= 18 || dy >= 18) continue;   // 18 px or more away: no effect on the chance
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (yRuin[q]) { if (d < 2) hd = 0; continue; }   // a narrow yard (user choice): none within 2 px of its box, the trees right beyond
                if (d < hd) hd = d;
            }
            if (hd < 3) continue;
            if (hd < 18) want *= (hd - 3) / 15;
            if ((cellRandom ? chance : rnd.NextDouble()) < want) trees.Add(new[]{ x, y });
        }
        foreach (var t in trees)
        {
            int fx = (int)NetRound(t[0]), fy = (int)NetRound(t[1]);
            string nm = TreeSprite(t[0], t[1]); int ang = Angles[(int)(Hash(fx, fy, 91) * 8) & 7];
            int vr = TreeVariant(nm, t[0], t[1]);
            if (RuinNear(t[0], t[1])) vr = 7;   // withered, by the ruined village
            objs.Add(new KeyValuePair<double, Action>(fy, () => { if (cd != null) cd.ops.Add(new ComposeOp { type = 0, name = nm, angle = ang, x = fx, y = fy, variant = vr }); Variant = vr; Stamp(nm, ang, fx, fy, true); Variant = 0; }));
        }
        SortNetFx(objs, (p, q) => p.Key.CompareTo(q.Key));   // same tie order in every host (see SortNetFx)
        foreach (var o in objs) o.Value();
        LastCompose = cd;
        Stage("objects");
        OutlineClusters(110); // trial 4: one outline around each clump of objects, none inside
        Stage("outline");
        InnerShade();
        ToneMatch(); // test: shift water / trees / ground toward the game's current background colours
        if (PaletteRule) ReducePalette(0); // fixed palette rule: terrain 24 + trees 36, building colours kept
        foreach (int i in bridgeRefl) if (!stamped[i] && kind[i] == 1) px[i] = Water[3];   // the bridges' reflections: the palette merged their few pixels into the water
        Stage("palette");
        if (Previews && Has3xPreviews) Save(System.IO.Path.Combine(outDir, "lake_map_sharp_3x.png"), 6);
        SaveLayers(outDir); Stage("layers");
        if (Focus) FocusBlur();
        SaveLights(outDir); Stage("lights"); SaveCloudData(outDir); if (Previews) SaveConditions(outDir); Stage("clouds");
        var houses = blds;

        var dir = outDir;   // the image adapter creates the folder on its first save
        Save(System.IO.Path.Combine(dir, "lake_map_native.png"), 1);
        Save(System.IO.Path.Combine(dir, "lake_map_1x.png"), 2);
        if (Previews && Has3xPreviews) Save(System.IO.Path.Combine(dir, "lake_map_3x.png"), 6);
        Stage("saved");
        return "colors " + ColorCount() + ", ok " + trees.Count + " trees, " + houses.Count + " buildings";
    }

    // ---------- Lakeside Village pack sprites (64x64 cells, 2x2 pixel blocks -> 32x32 native, pivot (16,23)) ----------
    public static string PackDir = null;
    internal class Spr { public int w, h; public int[] p; public int fx = 16, fy = 23; }   // fx, fy: the foot in the sprite (pack cells: (16,23); a bigger picture: its bottom row's middle)
    static Dictionary<string, Spr> sprCache = new Dictionary<string, Spr>();
    static readonly int[] Angles = { 0, 45, 90, 135, 180, 225, 270, 315 };
    internal static Spr GetSpr(string name, int angle)
    {
        string key = name + "/" + angle.ToString("000"); Spr s;
        if (sprCache.TryGetValue(key, out s)) return s;
        s = (LampScaleX > 1 || LampScaleY > 1) && name.StartsWith("lamps/", StringComparison.Ordinal) && (name.EndsWith("_off", StringComparison.Ordinal) || name.EndsWith("_on", StringComparison.Ordinal))
            ? HalfLamp(name, angle) : LoadSpr(name, angle);
        sprCache[key] = s; return s;
    }
    // Lamps can be drawn smaller than the pack's: every LampScaleX x LampScaleY block of the sprite around the foot
    // (16, 23) becomes one pixel. The block keeps its glass pixel when it has one (opaque in both, changed by ON), else
    // its first opaque pixel, the same position for OFF and ON, so the glass still lights up at night. Now 2 x 1: the
    // V2 small timber post (4x6 px) is kept as tall, at half the width (user choice: thinner). The V1 post used 2 x 2.
    public static int LampScaleX = 2, LampScaleY = 1;
    static Spr HalfLamp(string name, int angle)
    {
        string bas = name.Substring(0, name.LastIndexOf('_'));
        Spr off = LoadSpr(bas + "_off", angle), on = LoadSpr(bas + "_on", angle), src = name.EndsWith("_on", StringComparison.Ordinal) ? on : off;
        var h = new Spr { w = off.w, h = off.h }; h.p = new int[h.w * h.h];
        int fx = Math.Max(1, LampScaleX), fy = Math.Max(1, LampScaleY), nk = fx * fy;
        for (int sy = 0; sy < h.h; sy++) for (int sx = 0; sx < h.w; sx++)
        {
            int bx = 16 + (sx - 16) * fx, by = 23 + (sy - 23) * fy, pick = -1;
            for (int k = 0; k < nk && pick < 0; k++)
            {
                int qx = bx + k % fx, qy = by + k / fx; if (qx < 0 || qy < 0 || qx >= off.w || qy >= off.h || on.w != off.w || on.h != off.h) continue;
                int q = qy * off.w + qx; if (off.p[q] != 0 && on.p[q] != 0 && on.p[q] != off.p[q]) pick = q;
            }
            for (int k = 0; k < nk && pick < 0; k++)
            {
                int qx = bx + k % fx, qy = by + k / fx; if (qx < 0 || qy < 0 || qx >= off.w || qy >= off.h) continue;
                int q = qy * off.w + qx; if (src.p[q] != 0) pick = q;
            }
            h.p[sy * h.w + sx] = pick >= 0 ? src.p[pick] : 0;
        }
        return h;
    }
    // The newer special buildings (inn, smithy, chapel, boathouse) are drawn with rough, speckled colour; the older pack
    // houses are smooth with few flat tones. SimplifyNew flattens the new ones at load time to match: the sprite's
    // colours become SimplifyColors tones (k-means, fixed start), and a pixel whose tone at most one neighbour shares
    // takes the tone most of them have (3 or more). Window pixels (#302E29) and dark lines (outlines, doors) stay as they are.
    public static bool SimplifyNew = false; public static int SimplifyColors = 5;   // off: every new design now comes simplified from the artist
    static void Simplify(Spr s)
    {
        int n = s.w * s.h; var px0 = s.p; var keep = new bool[n];
        var count = new Dictionary<int, int>(); var cols = new List<int>();
        for (int i = 0; i < n; i++)
        {
            int c = px0[i]; if (c == 0) continue;
            if (c == WindowCol || R(c) * 0.3 + G(c) * 0.59 + B(c) * 0.11 < 60) { keep[i] = true; continue; }
            int v; if (!count.TryGetValue(c, out v)) cols.Add(c); count[c] = v + 1;
        }
        int k = Math.Min(SimplifyColors, cols.Count); if (k < 2) return;
        SortNetFx(cols, (a, b) => count[b] != count[a] ? count[b].CompareTo(count[a]) : a.CompareTo(b));   // a total order: no ties
        var cent = new List<int> { cols[0] };
        while (cent.Count < k)   // farthest-point start weighted by frequency (like ReduceSet)
        {
            int best = cols[0]; double bd = -1;
            foreach (var c in cols) { double d = 1e18; foreach (var m in cent) d = Math.Min(d, Dist2(c, m)); d *= Math.Sqrt(count[c]); if (d > bd) { bd = d; best = c; } }
            cent.Add(best);
        }
        var assign = new Dictionary<int, int>();
        for (int it = 0; it < 6; it++)
        {
            var sr = new double[k]; var sg = new double[k]; var sb = new double[k]; var sw = new double[k];
            foreach (var c in cols) { int bi = 0; double bd = 1e18; for (int q = 0; q < k; q++) { double d = Dist2(c, cent[q]); if (d < bd) { bd = d; bi = q; } } assign[c] = bi; double w = count[c]; sr[bi] += R(c) * w; sg[bi] += G(c) * w; sb[bi] += B(c) * w; sw[bi] += w; }
            for (int q = 0; q < k; q++)
            {
                if (sw[q] == 0) continue;
                int mean = unchecked((int)0xFF000000) | ((int)(sr[q] / sw[q]) << 16) | ((int)(sg[q] / sw[q]) << 8) | (int)(sb[q] / sw[q]);
                int snap = cent[q]; double bd = 1e18; foreach (var c in cols) if (assign[c] == q) { double d = Dist2(c, mean); if (d < bd) { bd = d; snap = c; } }
                cent[q] = snap;
            }
        }
        var lab = new int[n]; for (int i = 0; i < n; i++) lab[i] = px0[i] == 0 || keep[i] ? -1 : assign[px0[i]];
        var outp = new int[n];
        for (int y = 0; y < s.h; y++) for (int x = 0; x < s.w; x++)
        {
            int i = y * s.w + x; if (lab[i] < 0) { outp[i] = px0[i]; continue; }
            var votes = new int[k]; int same = 0;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue; int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= s.w || yy >= s.h) continue;
                int l = lab[yy * s.w + xx]; if (l < 0) continue; votes[l]++; if (l == lab[i]) same++;
            }
            int t = lab[i];
            if (same <= 1) { int bv = 0; for (int q = 0; q < k; q++) if (votes[q] > bv) { bv = votes[q]; t = q; } if (bv < 3) t = lab[i]; }   // a speck: the tone most neighbours have
            outp[i] = cent[t];
        }
        s.p = outp;
    }
    static Spr LoadSpr(string name, int angle)
    {
        Spr s;
        string path = System.IO.Path.Combine(PackDir, name.Replace('/', System.IO.Path.DirectorySeparatorChar), angle.ToString("000") + ".png");
        int bw, bh; var b = Img.Load(path, out bw, out bh);
        s = new Spr { w = bw / 2, h = bh / 2 }; s.p = new int[s.w * s.h];
        for (int y = 0; y < s.h; y++) for (int x = 0; x < s.w; x++) { int c = b[(y * 2) * bw + x * 2]; s.p[y * s.w + x] = ((c >> 24) & 255) < 128 ? 0 : c | unchecked((int)0xFF000000); }
        if (s.w != 32 || s.h != 32) { s.fx = s.w / 2; s.fy = s.h - 1; }   // a picture bigger than a pack cell (the castle pieces) stands on its bottom row's middle
        // the V2 variants (lvx_*) come simplified from the artist; only the four base designs still need it
        if (SimplifyNew && SpecialFamily(name) >= 0 && name.IndexOf("/lvx_", StringComparison.Ordinal) < 0) Simplify(s);
        return s;
    }
    static List<int> packColors = new List<int>();
    // stamp at map point (x,y) = sprite foot pivot; optional drop shadow on the terrain (lower-right, palette darkening)
    public static bool PaletteRule = true;
    public static int Variant = 0; // per-tree colour variant set by the caller
    static double TintAmount(int c) { double l = R(c) * 0.3 + G(c) * 0.59 + B(c) * 0.11; return Math.Max(0.15, Math.Min(1, (l - 55) / 80.0)); }
    internal static int Tint(int c, int v)
    {
        switch (v)
        {
            case 1: return Lift(c, 1.16);                                  // lighter
            case 2: return Lift(c, 0.8);                                   // darker
            case 3: { int r = R(c), g = G(c), b = B(c); return unchecked((int)0xFF000000) | (Math.Min(255, (int)(r * 0.9)) << 16) | (Math.Min(255, (int)(g * 0.96)) << 8) | Math.Min(255, (int)(b * 1.06)); } // slightly cooler and darker, muted (no bright teal)
            case 4: { int r = R(c), g = G(c), b = B(c); int t = unchecked((int)0xFF000000) | (Math.Min(255, (int)(r * 1.08)) << 16) | (Math.Min(255, (int)(g * 0.86)) << 8) | Math.Min(255, (int)(b * 0.78)); return Mix(c, t, TintAmount(c)); }  // orange (weaker on dark shades so rims do not turn red)
            case 5: { int r = R(c), g = G(c), b = B(c); int t = unchecked((int)0xFF000000) | (Math.Min(255, (int)(r * 0.86)) << 16) | (Math.Min(255, (int)(g * 0.72)) << 8) | Math.Min(255, (int)(b * 0.64)); return Mix(c, t, TintAmount(c)); }  // warm brown, not red
            case 6: { int r = R(c), g = G(c), b = B(c); return unchecked((int)0xFF000000) | (Math.Min(255, (int)(r * 1.14)) << 16) | (Math.Min(255, (int)(g * 1.04)) << 8) | Math.Min(255, (int)(b * 0.7)); }  // olive / warmer green
            case 7:   // withered (by the ruined village): its brightness on six dry browns (kept as drawn: castleCols)
            {
                int f = Faded(c); double l = R(f) * 0.3 + G(f) * 0.59 + B(f) * 0.11; int best = WitherTones[0]; double bd = 1e9;
                foreach (int t in WitherTones) { double d = Math.Abs(R(t) * 0.3 + G(t) * 0.59 + B(t) * 0.11 - l); if (d < bd) { bd = d; best = t; } }
                return best;
            }
        }
        return c;
    }
    static void Stamp(string name, int angle, int x, int y, bool shadow)
    {
        var s = GetSpr(name, angle); int ox = (x + OX) / 2 - s.fx, oy = (y + OY) / 2 - s.fy;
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
            int[] refl = name.StartsWith("buildings", StringComparison.Ordinal) ? new[]{ Water[3], Water[4], C("#5f6a78") } : new[]{ Water[0], Water[1], C("#2f3f3c"), C("#34403f") };
            int rc = refl[(int)(Hash(x, y, 97) * refl.Length) % refl.Length];
            for (int sy = 0; sy <= s.fy; sy++) for (int sx = 0; sx < s.w; sx++)
            {
                if (s.p[sy * s.w + sx] == 0) continue;
                int ty = fy + (s.fy - sy) + 1, tx = ox + sx;
                
                if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue;
                int i = ty * W + tx; if (kind[i] != 1 || stamped[i]) continue;
                px[i] = rc;
            }
        }
        if (shadow && name.StartsWith("buildings/castle_", StringComparison.Ordinal))
        {
            // light from the upper left (user choice): the castle's whole outline falls CastleShadow px right and down on
            // the ground beside it, each ground pixel darkened once (the usual squashed shadow hid under the big castle)
            var shaded = new HashSet<int>();
            for (int sy = 0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++)
            {
                if (s.p[sy * s.w + sx] == 0) continue;
                int tx = ox + sx + CastleShadow, ty = oy + sy + CastleShadow;
                if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue; int i = ty * W + tx;
                if (!stamped[i] && shaded.Add(i)) { px[i] = Darker(px[i]); sunShadow[i] = true; }
            }
        }
        else if (shadow && name == MineName)
        {
            // a mine is a low, wide mound: the usual squashed shadow would hide under it. Its lower part (from sprite row 15)
            // falls MineShadow px right and down instead, each ground pixel darkened once (user choice: a visible shadow)
            var shaded = new HashSet<int>();
            for (int sy = 15; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++)
            {
                if (s.p[sy * s.w + sx] == 0) continue;
                int tx = ox + sx + MineShadow, ty = oy + sy + MineShadow;
                if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue; int i = ty * W + tx;
                if (!stamped[i] && shaded.Add(i)) { px[i] = Darker(px[i]); sunShadow[i] = true; }
            }
        }
        else if (shadow)
        {
            // light from the upper left (user choice): the whole outline falls ObjShadow px right and down, each ground
            // pixel darkened once
            var shaded = new HashSet<int>();
            for (int sy = 0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++)
            {
                if (s.p[sy * s.w + sx] == 0) continue;
                int tx = ox + sx + ObjShadow, ty = oy + sy + ObjShadow;
                if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue; int i = ty * W + tx;
                if (!stamped[i] && shaded.Add(i)) { px[i] = Darker(px[i]); sunShadow[i] = true; }
            }
        }
        bool isBld = name.StartsWith("buildings", StringComparison.Ordinal), isVeg = name.StartsWith("vegetation", StringComparison.Ordinal);
        bool isTree = name.StartsWith("vegetation/tree", StringComparison.Ordinal);   // asked once, not per pixel
        bool isLamp = name.StartsWith("lamps/", StringComparison.Ordinal);
        int fam = isBld ? SpecialFamily(name) : -1; if (fam >= 0) specialFamilies |= 1 << fam;
        if (name == MineName) specialFamilies |= 16;   // a mine on the map (its colours in ReducePalette)
        // a lamp's glass: the pixels its ON sprite changes (they light up at night)
        Spr lampOn = isLamp && name.EndsWith("_off", StringComparison.Ordinal) ? GetSpr(name.Substring(0, name.Length - 4) + "_on", angle) : null;
        int ruinTop = 0; if (stampRuin) { ruinTop = s.h; for (int k = 0; k < s.w * s.h; k++) if (s.p[k] != 0) { ruinTop = k / s.w; break; } }   // its top row (the roof)
        for (int sy = 0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++)
        {
            int c = s.p[sy * s.w + sx]; if (c == 0) continue;
            int tx = ox + sx, ty = oy + sy; if (tx < 0 || ty < 0 || tx >= W || ty >= H) continue;
            if (stampRuin && isBld) c = RuinColor(s, sx, sy, ruinTop, tx, ty);   // an abandoned house
            if (Variant != 0 && isVeg) c = Tint(c, Variant);
            if (isTree)
            {
                // crown volume that survives overlap: lit rim on the upper-left, shaded rim along the bottom
                bool up = sy == 0 || s.p[(sy - 1) * s.w + sx] == 0, left = sx == 0 || s.p[sy * s.w + sx - 1] == 0;
                bool down = sy == s.h - 1 || s.p[(sy + 1) * s.w + sx] == 0, down2 = sy >= s.h - 2 || s.p[(sy + 2) * s.w + sx] == 0;
                if (up || (left && !down)) c = Lift(c, 1.22);
                else if (down) c = Lift(c, 0.62);
                else if (down2) c = Lift(c, 0.8);
            }
            px[ty * W + tx] = c; stamped[ty * W + tx] = true; owner[ty * W + tx] = curOwner; objId[ty * W + tx] = curObj; AddSpriteCol(c);
            if (Variant == 7 && isVeg) castleCols.Add(c);   // a withered tree keeps its dry browns
            if (isBld) { bldCols.Add(c); if (stampRuin || name.StartsWith("buildings/castle_", StringComparison.Ordinal)) castleCols.Add(c); treeMask[ty * W + tx] = false; if (!stampRuin && s.p[sy * s.w + sx] == (name == MineName ? MineDoorCol : WindowCol)) { windows.Add(ty * W + tx); windowAng.Add(name.StartsWith("buildings/", StringComparison.Ordinal) ? WindowFaceAt(name, angle, sx, sy) : 0); windowObj.Add(curObj); } }   // the castle's windows all face the front (a side facing lit the open ground between its towers)
            else if (isTree) treeMask[ty * W + tx] = true;
            else if (isLamp)
            {
                lampCols.Add(c);
                if (lampOn != null && lampOn.w == s.w && lampOn.h == s.h && lampOn.p[sy * s.w + sx] != 0 && lampOn.p[sy * s.w + sx] != s.p[sy * s.w + sx]) { lampLight.Add(ty * W + tx); lampLightObj.Add(curObj); }
            }
        }
        if (isBld)
        {
            // footprint on screen (native px) for the side/back window lights
            int x0 = 999, x1 = -1, y0 = 999, y1 = -1;
            for (int sy = 0; sy < s.h; sy++) for (int sx = 0; sx < s.w; sx++) if (s.p[sy * s.w + sx] != 0) { x0 = Math.Min(x0, sx); x1 = Math.Max(x1, sx); y0 = Math.Min(y0, sy); y1 = Math.Max(y1, sy); }
            if (x1 >= 0 && name != MineName && !stampRuin) bRects.Add(new[]{ ox + x0, oy + y0, ox + x1, oy + y1, x + y * 7, curObj, name == CastleFront ? 1 : 0, angle });   // a mine has one opening, lit in front only; the castle's front wall has no back light (it would light its own court)
        }
    }
    static List<int[]> bRects = new List<int[]>(); // x0,y0,x1,y1,seed,owner object id,no back light,pack angle
    // Which way a window pixel shines (returned as a pack angle: 0 down, 45 down-right, 315 down-left). A window lights
    // along its own wall's facing (user choice: a building stands at one of the 8 pack angles, so its four walls face
    // that angle, +90, +180 and +270, and so does its light). Only walls facing down the screen (down, down-left,
    // down-right) are seen: one facing sideways is seen edge on, so a window pixel is never on it (user: a window near a
    // house's right edge lit the side instead of the front). A building square to the screen therefore always lights
    // down; on a turned one the front corner (the middle of its sprite's lowest row) parts its down-left wall from its
    // down-right wall, so a window left of it lights down-left and one right of it down-right (user: a window right of
    // the corner lit down-left); one right above the corner takes the wall that leaves its sprite soonest.
    // Screen steps per pack angle: 0 = down, 90 = right.
    static readonly int[] DirDx = { 0, 1, 1, 1, 0, -1, -1, -1 }, DirDy = { 1, 1, 0, -1, -1, -1, 0, 1 };   // angle / 45
    static int WindowFacing(Spr s, int sx, int sy, int angle)
    {
        int a0 = ((angle % 360) + 360) % 360 / 45 * 45;
        if (a0 % 90 == 0) return 0;   // square to the screen: its front
        int low = -1; long sumX = 0, cnt = 0;   // the front corner: the lowest row of the sprite
        for (int y = s.h - 1; y >= 0 && low < 0; y--) for (int x = 0; x < s.w; x++) if (s.p[y * s.w + x] != 0) { low = y; sumX += x; cnt++; }
        if (cnt > 0 && sx * cnt > sumX) return 45;
        if (cnt > 0 && sx * cnt < sumX) return 315;
        int best = a0, bestSteps = int.MaxValue;
        foreach (int turn in new[] { 0, 90, 270, 180 })
        {
            int a = (a0 + turn) % 360, d = a / 45;
            if (DirDy[d] <= 0) continue;   // a wall facing sideways or away: not seen (its light comes from LightEmitters' hidden walls)
            int k = 1;
            for (; k <= 16; k++)
            {
                int x = sx + DirDx[d] * k, y = sy + DirDy[d] * k;
                if (x < 0 || y < 0 || x >= s.w || y >= s.h || s.p[y * s.w + x] == 0) break;
            }
            if (k < bestSteps) { bestSteps = k; best = a; }
        }
        return best;
    }
    // Per window, not per pixel (user choice: every building's 8 views analysed, wrong ones fixed by hand): a window is a
    // 4-connected group of window pixels in one sprite at one pack angle, numbered in scan order (top row first) by its
    // first pixel, and all of it lights one way. Automatic: WindowFacing at its first pixel, with the window's middle in
    // place of the pixel for the side of a turned building's front corner. The pack's window_facing.csv (written and
    // drawn as a numbered arrow sheet by tools/window_facing.ps1) overrides it per window: building,angle,window,x,y,auto,
    // facing (x,y = its first pixel, facing a pack angle: 0 down, 45 down-right, 315 down-left). A row whose window is
    // gone (the sprite changed) is ignored. Read again by each Build (ResetState), so an edit shows on the next map.
    public const string WindowFacingFile = "window_facing.csv";
    public sealed class WindowInfo { public string Building; public int Angle, Number, X, Y, Auto, Facing, SpriteW, SpriteH; public List<int> Pixels = new List<int>(); }
    static Dictionary<string, List<WindowInfo>> windowTables = new Dictionary<string, List<WindowInfo>>();
    static Dictionary<string, int> windowFacingFix;   // "building|angle|x|y" -> facing, from the pack's file
    static Dictionary<string, int[]> windowFaceMaps = new Dictionary<string, int[]>();   // "name|angle" -> facing per sprite pixel (-1 none)
    static void LoadWindowFacingFix()
    {
        windowFacingFix = new Dictionary<string, int>();
        if (PackDir == null) return;
        string path = System.IO.Path.Combine(PackDir, WindowFacingFile); if (!System.IO.File.Exists(path)) return;
        foreach (var raw in System.IO.File.ReadAllLines(path))
        {
            string line = raw.Trim(); if (line.Length == 0 || line[0] == '#' || line.StartsWith("building", StringComparison.Ordinal)) continue;
            var f = line.Split(','); if (f.Length < 7) continue;
            int ang, x, y, face;
            if (!int.TryParse(f[1].Trim(), out ang) || !int.TryParse(f[3].Trim(), out x) || !int.TryParse(f[4].Trim(), out y) || !int.TryParse(f[6].Trim(), out face)) continue;
            windowFacingFix[f[0].Trim() + "|" + ang + "|" + x + "|" + y] = ((face % 360) + 360) % 360 / 45 * 45;
        }
    }
    /// <summary>Every window of a building sprite at a pack angle, numbered, with its automatic and its used facing
    /// (building = the folder name under buildings/, e.g. cottage_front). Needs PackDir.</summary>
    public static List<WindowInfo> WindowTable(string building, int angle)
    {
        string name = "buildings/" + building, key = building + "|" + angle;
        List<WindowInfo> list;
        if (windowTables.TryGetValue(key, out list)) return list;
        if (windowFacingFix == null) LoadWindowFacingFix();
        list = new List<WindowInfo>();
        var s = GetSpr(name, angle);
        int col = name == MineName ? MineDoorCol : WindowCol;
        bool castle = name.StartsWith("buildings/castle_", StringComparison.Ordinal);
        var seen = new bool[s.w * s.h]; var q = new Queue<int>();
        int low = -1; long lowSum = 0, lowCnt = 0;   // a turned building's front corner: the middle of the sprite's lowest row
        for (int y = s.h - 1; y >= 0 && low < 0; y--) for (int x = 0; x < s.w; x++) if (s.p[y * s.w + x] != 0) { low = y; lowSum += x; lowCnt++; }
        for (int i0 = 0; i0 < s.w * s.h; i0++)
        {
            if (seen[i0] || s.p[i0] != col) continue;
            var wi = new WindowInfo { Building = building, Angle = angle, Number = list.Count + 1, X = i0 % s.w, Y = i0 / s.w, SpriteW = s.w, SpriteH = s.h };
            seen[i0] = true; q.Enqueue(i0);
            while (q.Count > 0)
            {
                int i = q.Dequeue(); wi.Pixels.Add(i); int x = i % s.w, y = i / s.w;
                for (int d = 0; d < 4; d++)
                {
                    int xx = x + (d == 0 ? 1 : d == 1 ? -1 : 0), yy = y + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    if (xx < 0 || yy < 0 || xx >= s.w || yy >= s.h) continue; int j = yy * s.w + xx;
                    if (!seen[j] && s.p[j] == col) { seen[j] = true; q.Enqueue(j); }
                }
            }
            int a0 = ((angle % 360) + 360) % 360 / 45 * 45;
            if (castle || a0 % 90 == 0) wi.Auto = 0;   // square to the screen (and the castle's windows): the front
            else
            {
                long sx2 = 0; foreach (int i in wi.Pixels) sx2 += i % s.w;   // the window's middle against the corner
                long l = sx2 * lowCnt, r = lowSum * wi.Pixels.Count;
                wi.Auto = lowCnt > 0 && l > r ? 45 : lowCnt > 0 && l < r ? 315 : WindowFacing(s, wi.X, wi.Y, angle);
            }
            int fix; wi.Facing = !castle && windowFacingFix.TryGetValue(building + "|" + angle + "|" + wi.X + "|" + wi.Y, out fix) ? fix : wi.Auto;
            list.Add(wi);
        }
        windowTables[key] = list; return list;
    }
    // the facing of the window pixel (sx, sy) of a building sprite
    static int WindowFaceAt(string name, int angle, int sx, int sy)
    {
        string key = name + "|" + angle; int[] map;
        if (!windowFaceMaps.TryGetValue(key, out map))
        {
            var s = GetSpr(name, angle); map = new int[s.w * s.h]; for (int i = 0; i < map.Length; i++) map[i] = -1;
            foreach (var wi in WindowTable(name.Substring("buildings/".Length), angle)) foreach (int i in wi.Pixels) map[i] = wi.Facing;
            windowFaceMaps[key] = map;
        }
        var sp = GetSpr(name, angle); int v = map[sy * sp.w + sx]; return v < 0 ? 0 : v;
    }
    // The windows (and doors) of each of a building's four walls as seen while it turns (user choice: a wall hidden in
    // one view keeps the windows it showed in the others). Wall o (0 front, 90, 180 back, 270) of a building at pack
    // angle a faces a + o on screen; it is seen in the views where it faces down (square: all of its width, from the
    // left x0 to the right x1 of the sprite) or down-left / down-right (turned: from the left end to the front corner,
    // the middle of the lowest row, or from that corner to the right end). Each window: its place t along the wall,
    // 0..1 from the wall's left end seen from outside (a turn keeps that the same). Per wall the view that shows the
    // most windows on it, a square one on a tie. null: a picture with fewer than 8 views (the castle's pieces).
    static Dictionary<string, List<double>[]> wallWindows = new Dictionary<string, List<double>[]>();
    public static List<double>[] WallWindows(string building)
    {
        List<double>[] walls;
        if (wallWindows.TryGetValue(building, out walls)) return walls;
        string name = "buildings/" + building;
        bool all = PackDir != null && name != MineName;
        for (int a = 0; a < 360 && all; a += 45) all = System.IO.File.Exists(System.IO.Path.Combine(PackDir, name.Replace('/', System.IO.Path.DirectorySeparatorChar), a.ToString("000") + ".png"));
        if (!all) { wallWindows[building] = null; return null; }
        walls = new List<double>[4]; for (int k = 0; k < 4; k++) walls[k] = new List<double>();
        foreach (int a in new[] { 0, 90, 180, 270, 45, 135, 225, 315 })   // square views first: they win a tie
        {
            var s = GetSpr(name, a);
            int x0 = int.MaxValue, x1 = -1, low = -1; long lowSum = 0, lowCnt = 0;
            for (int y = 0; y < s.h; y++) for (int x = 0; x < s.w; x++) if (s.p[y * s.w + x] != 0) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); }
            for (int y = s.h - 1; y >= 0 && low < 0; y--) for (int x = 0; x < s.w; x++) if (s.p[y * s.w + x] != 0) { low = y; lowSum += x; lowCnt++; }
            if (x1 < 0) continue;
            double cx = lowCnt > 0 ? (double)lowSum / lowCnt : (x0 + x1) * 0.5;
            var found = new List<double>[4]; for (int k = 0; k < 4; k++) found[k] = new List<double>();
            foreach (var wi in WindowTable(building, a))
            {
                int f = wi.Facing; if ((f != 0 && f != 45 && f != 315) || ((f - a) % 90 + 90) % 90 != 0) continue;   // only walls facing down the screen are seen
                long sum = 0; foreach (int i in wi.Pixels) sum += i % s.w;
                double mx = (double)sum / wi.Pixels.Count, t;
                if (f == 0) t = (mx - x0) / Math.Max(1, x1 - x0);
                else if (f == 45) t = (mx - cx) / Math.Max(1.0, x1 - cx);
                else t = (mx - x0) / Math.Max(1.0, cx - x0);
                found[((f - a) % 360 + 360) % 360 / 90].Add(Math.Max(0, Math.Min(1, t)));
            }
            for (int k = 0; k < 4; k++) if (found[k].Count > walls[k].Count) walls[k] = found[k];
        }
        wallWindows[building] = walls; return walls;
    }
    // The lights of a building's hidden walls in one view, in sprite px: {x, y, facing} (facing a pack angle on screen:
    // 90 right, 270 left, 180 up, 135 up-right, 225 up-left). Automatic (user choice: a wall's position and direction
    // matter, not how many windows it has): one light per hidden wall that showed windows in the other views, at the
    // middle of their places on it (WallWindows' t), first put on the box edge (square views: the left and right edges
    // and the top; turned views: the upper-left and upper-right edges of the diamond in the box), then moved along its
    // direction onto the sprite's outline (the first empty pixel outside the building), so it starts right at the wall.
    // The pack's hidden_lights.csv (building,angle,x,y,facing; written by tools/window_editor.ps1, where they are set by
    // hand on the pictures) replaces a view's automatic lights by its own rows (facing -1: that view has none).
    // null: the picture has fewer than 8 views, its walls are not known.
    public const string HiddenLightsFile = "hidden_lights.csv";
    static Dictionary<string, List<int[]>> hiddenFix;   // "building|angle" -> rows {x, y, facing}
    static Dictionary<string, List<int[]>> hiddenAuto = new Dictionary<string, List<int[]>>();
    static void LoadHiddenFix()
    {
        hiddenFix = new Dictionary<string, List<int[]>>();
        if (PackDir == null) return;
        string path = System.IO.Path.Combine(PackDir, HiddenLightsFile); if (!System.IO.File.Exists(path)) return;
        foreach (var raw in System.IO.File.ReadAllLines(path))
        {
            string line = raw.Trim(); if (line.Length == 0 || line[0] == '#' || line.StartsWith("building", StringComparison.Ordinal)) continue;
            var f = line.Split(','); if (f.Length < 5) continue;
            int ang, x, y, face;
            if (!int.TryParse(f[1].Trim(), out ang) || !int.TryParse(f[2].Trim(), out x) || !int.TryParse(f[3].Trim(), out y) || !int.TryParse(f[4].Trim(), out face)) continue;
            string key = f[0].Trim() + "|" + (((ang % 360) + 360) % 360 / 45 * 45);
            List<int[]> rows; if (!hiddenFix.TryGetValue(key, out rows)) { rows = new List<int[]>(); hiddenFix[key] = rows; }
            rows.Add(new[]{ x, y, face < 0 ? -1 : ((face % 360) + 360) % 360 / 45 * 45 });
        }
    }
    /// <summary>The automatic hidden-wall lights of a building view, sprite px {x, y, facing}; null: fewer than 8 views.</summary>
    public static List<int[]> HiddenLightsAuto(string building, int angle)
    {
        int a0 = ((angle % 360) + 360) % 360 / 45 * 45; string key = building + "|" + a0;
        List<int[]> list;
        if (hiddenAuto.TryGetValue(key, out list)) return list;
        var walls = WallWindows(building);
        if (walls == null) { hiddenAuto[key] = null; return null; }
        var s = GetSpr("buildings/" + building, a0);
        int bx0 = int.MaxValue, by0 = int.MaxValue, bx1 = -1, by1 = -1;
        for (int y = 0; y < s.h; y++) for (int x = 0; x < s.w; x++) if (s.p[y * s.w + x] != 0) { bx0 = Math.Min(bx0, x); bx1 = Math.Max(bx1, x); by0 = Math.Min(by0, y); by1 = Math.Max(by1, y); }
        list = new List<int[]>();
        if (bx1 >= 0)
        {
            int midY = (by0 + by1) / 2 + 1, midX = (bx0 + bx1) / 2;
            for (int o = 0; o < 360; o += 90)
            {
                int f = (a0 + o) % 360;
                if (f == 0 || f == 45 || f == 315 || walls[o / 90].Count == 0) continue;   // a wall seen in this view (its windows are pixels), or one with none
                double t = 0; foreach (double v in walls[o / 90]) t += v; t /= walls[o / 90].Count;
                double u = 0.2 + 0.6 * t;   // t: 0..1 from the wall's left end seen from outside; kept off the corners
                int x, y;
                if (f == 90) { x = bx1 + 1; y = midY + (int)NetRound((0.5 - u) * (by1 - by0) * 0.5); }   // front -> back
                else if (f == 270) { x = bx0 - 1; y = midY + (int)NetRound((u - 0.5) * (by1 - by0) * 0.5); }   // back -> front
                else if (f == 180) { x = midX + (int)NetRound((0.5 - u) * (bx1 - bx0) * 0.6); y = by0 - 1; }   // right -> left
                else if (f == 225) { x = (int)NetRound(midX - 1 + (bx0 - midX) * u); y = (int)NetRound(by0 - 1 + (midY - by0) * u); }   // top corner -> left corner
                else { x = (int)NetRound(bx1 + 1 + (midX - bx1) * u); y = (int)NetRound(midY - 1 + (by0 - midY) * u); }   // 135: right corner -> top corner
                // onto the outline: out of the building if the point is on it, else in until the next step would be on it
                int sdx = DirDx[f / 45], sdy = DirDy[f / 45];
                Func<int, int, bool> on = (xx, yy) => xx >= 0 && yy >= 0 && xx < s.w && yy < s.h && s.p[yy * s.w + xx] != 0;
                if (on(x, y)) { for (int k = 0; k < 40 && on(x, y); k++) { x += sdx; y += sdy; } }
                else
                {
                    int k = 0; while (k < 40 && !on(x - sdx * (k + 1), y - sdy * (k + 1))) k++;
                    if (k < 40) { x -= sdx * k; y -= sdy * k; }
                }
                list.Add(new[]{ x, y, f });
            }
        }
        hiddenAuto[key] = list; return list;
    }
    /// <summary>The hidden-wall lights a building view uses (hand-set if the pack's file has rows for it, else
    /// automatic), sprite px {x, y, facing}; fixedByHand tells which. null: fewer than 8 views.</summary>
    public static List<int[]> HiddenLights(string building, int angle, out bool fixedByHand)
    {
        if (hiddenFix == null) LoadHiddenFix();
        int a0 = ((angle % 360) + 360) % 360 / 45 * 45; List<int[]> rows;
        fixedByHand = hiddenFix.TryGetValue(building + "|" + a0, out rows);
        if (!fixedByHand) return HiddenLightsAuto(building, a0);
        var list = new List<int[]>(); foreach (var r in rows) if (r[2] >= 0) list.Add(r);
        return list;
    }
    /// <summary>Forget the window facings and hidden-wall lights read so far (the editor saved new ones).</summary>
    public static void ReloadWindowData()
    {
        windowTables.Clear(); windowFaceMaps.Clear(); wallWindows.Clear(); hiddenAuto.Clear(); windowFacingFix = null; hiddenFix = null;
    }
    // A building's hidden-wall lights on the map: the box bx0..by1 is its sprite's opaque box on screen, so sprite px map
    // to screen by that offset. Each {x, y, dirx, diry, strength}: sideways 0.75, up 0.55, up-left / up-right 0.6 (any
    // other hand-set facing 0.75). noBack: none up or behind (the castle's front wall). null: fewer than 8 views.
    public static List<double[]> HiddenWallLights(string building, int angle, int bx0, int by0, int bx1, int by1, bool noBack)
    {
        bool byHand; var src = HiddenLights(building, angle, out byHand); if (src == null) return null;
        var s = GetSpr("buildings/" + building, ((angle % 360) + 360) % 360 / 45 * 45);
        int sx0 = int.MaxValue, sy0 = int.MaxValue;
        for (int y = 0; y < s.h; y++) for (int x = 0; x < s.w; x++) if (s.p[y * s.w + x] != 0) { sx0 = Math.Min(sx0, x); sy0 = Math.Min(sy0, y); }
        const double D = 0.70710678118654757;   // 1 / sqrt(2)
        var list = new List<double[]>();
        foreach (var r in src)
        {
            int f = r[2], d = f / 45; if (noBack && f != 90 && f != 270) continue;
            double l = DirDx[d] != 0 && DirDy[d] != 0 ? D : 1;
            list.Add(new double[]{ bx0 - sx0 + r[0], by0 - sy0 + r[1], DirDx[d] * l, DirDy[d] * l, f == 180 ? 0.55 : f == 135 || f == 225 ? 0.6 : 0.75 });
        }
        return list;
    }
    // street lamps (random layout): placed along the village roads by GenLayout (name, angle, x, y in core px); their
    // glass pixels (where the ON sprite differs from the OFF one) become round light sources at night
    static List<object[]> lamps = new List<object[]>();
    static List<int> lampLight = new List<int>(), lampLightObj = new List<int>();
    static HashSet<int> lampCols = new HashSet<int>();   // lamp colours: reduced with the buildings' set, not the trees'
    static HashSet<int> castleCols = new HashSet<int>();   // colours kept as drawn (never reduced): the castle's (the artist's colours) and the ruins' (their faded look)
    static readonly List<int[]> ruins = new List<int[]>();   // the abandoned houses (core foot x, y)
    static HashSet<int> ruinFeet = new HashSet<int>();       // their feet (native y * 100000 + x): layer group ruin
    static bool stampRuin;                                   // Stamp draws the current building as a ruin
    // the ruined village's surroundings (user choice): within ruinArea (core x, y, radius) the ground fades to dry grey-brown
    // and the trees wither, more toward its middle; the edge follows a smooth noise field, so it breaks up in patches (no
    // speckle) and the land turns back to green naturally
    static int[] ruinArea;
    static bool RuinNear(double x, double y)
    {
        if (ruinArea == null) return false;
        double dx = x - ruinArea[0], dy = y - ruinArea[1], t = 1 - Math.Sqrt(dx * dx + dy * dy) / ruinArea[2];
        if (t >= 0.35) return true;   // the village itself and its near woods: all withered, not a green tree among them (user choice)
        return t > 0 && VNoise(x * 0.045, y * 0.045, 733) < t * 2.2 - 0.1;   // further out: patches, thinning to green
    }
    // the ruined village's own ground: dry through and through (85 % dry grey-brown), no green left
    static int DryGround(int c)
    {
        double l = R(c) * 0.3 + G(c) * 0.59 + B(c) * 0.11;
        int dry = unchecked((int)0xFF000000) | (Math.Min(255, (int)(l * 1.08)) << 16) | (Math.Min(255, (int)(l * 0.96)) << 8) | Math.Min(255, (int)(l * 0.78));
        return Mul(Mix(dry, c, 0.15), 0.94);
    }
    static int Faded(int c)
    {
        double l = R(c) * 0.3 + G(c) * 0.59 + B(c) * 0.11;
        int dry = unchecked((int)0xFF000000) | (Math.Min(255, (int)(l * 1.08)) << 16) | (Math.Min(255, (int)(l * 0.96)) << 8) | Math.Min(255, (int)(l * 0.78));
        return Mul(Mix(dry, c, 0.6), 0.94);
    }
    static bool IsRuin(object[] b) { foreach (var r in ruins) if (r[0] == (int)b[2] && r[1] == (int)b[3]) return true; return false; }
    // a ruin's pixel: a window boarded up (no light), a hole in the upper roof now and then, moss along the bottom and the
    // roof edge, the rest faded (half grey) and darker
    internal static int RuinColor(Spr s, int sx, int sy, int topRow, int tx, int ty)
    {
        int c = s.p[sy * s.w + sx];
        if (c == WindowCol) return C("#4a3b2c");
        bool roofEdge = sy == 0 || s.p[(sy - 1) * s.w + sx] == 0;
        bool upper = sy < topRow + (s.fy - topRow) * 0.45;
        if (upper && !roofEdge && Hash(tx, ty, 611) < 0.12) return C("#2b2723");
        if ((sy >= s.fy - 2 || roofEdge) && Hash(tx, ty, 612) < 0.18) return C("#56653f");
        // faded: the pixel's brightness (a little darker) on the ruin's own five grey-brown steps (stepped, few colours)
        double l = (R(c) * 0.3 + G(c) * 0.59 + B(c) * 0.11) * 0.88;
        int best = RuinTones[0]; double bd = 1e9;
        foreach (int t in RuinTones) { double lt = R(t) * 0.3 + G(t) * 0.59 + B(t) * 0.11, d = Math.Abs(lt - l); if (d < bd) { bd = d; best = t; } }
        return best;
    }
    static readonly int[] WitherTones = { C("#2e2520"), C("#46372b"), C("#5f4a37"), C("#795f47"), C("#93785d"), C("#ac9377") };   // dry browns, no olive (it read as green)
    static readonly int[] RuinTones = { C("#36322d"), C("#4d4740"), C("#665f55"), C("#80786b"), C("#9b9284") };
    static int specialFamilies;                          // bit per special building family stamped (inn, smithy, chapel, boathouse)
    static HashSet<int> specialFeet = new HashSet<int>();  // feet (native y * 100000 + x) of the landmark buildings: layer group special
    // random place names from word parts (A-Z only: the app writes them in its pixel letters), never the same twice on
    // one map; its own Random, so nothing else changes
    class PlaceNamer
    {
        static readonly string[] Head = { "ASH", "BRAM", "CRAN", "DUN", "EL", "FERN", "GLEN", "HOL", "IVY", "KIL", "LAR", "MAR", "NOR", "OAK", "PEN", "QUIL", "RAV", "SAL", "THORN", "UL",
                                          "VAL", "WIL", "YAR", "ALD", "BEL", "COR", "DRAY", "EB", "FAL", "GRIM", "HAZ", "LIN", "MOR", "ROS", "STON", "TAL", "WEST", "EAST", "WOLF", "BIRCH" };
        static readonly string[] Tail = { "FORD", "WICK", "DALE", "MERE", "TON", "BURY", "HOLM", "STEAD", "WOOD", "BROOK", "FIELD", "MOOR", "HAM", "LEY", "GATE", "CROFT", "HURST", "WELL", "SHAW", "COMBE" };
        static readonly string[] Keep = { "HOLD", "SPIRE", "KEEP", "GARD", "MONT", "CREST", "WATCH", "HELM" };
        static readonly string[] MineHead = { "IRON", "COPPER", "DEEP", "BLACK", "GREY", "SILVER", "STONE", "COAL", "TIN", "RED", "GOLD", "DARK" };
        static readonly string[] MineTail = { "DEEP", "HOLLOW", "DELVE", "PIT", "SHAFT", "GORGE", "VEIN", "DIG" };
        readonly Random r; readonly HashSet<string> used = new HashSet<string>();
        public PlaceNamer(int seed) { r = new Random(seed); }
        string Pick(string[] a, string[] b)
        {
            for (int t = 0; t < 200; t++) { string s = a[r.Next(a.Length)] + b[r.Next(b.Length)]; if (s.Length <= 12 && used.Add(s)) return s; }
            for (int k = 2; ; k++) { string s = a[r.Next(a.Length)] + b[r.Next(b.Length)] + k; if (used.Add(s)) return s; }   // (never needed on a real map)
        }
        public string Castle() { return Pick(Head, Keep); }
        public string Village() { return Pick(Head, Tail); }
        public string Mine() { return Pick(MineHead, MineTail); }
    }
    static Dictionary<int, int> villageOfFoot = new Dictionary<int, int>();   // foot (native y * 100000 + x) -> village (1-based) of a village building
    static List<int[]> villageCentres = new List<int[]>();   // each village: centre x, y (core) and size, in village order
    public const string MineName = "buildings/mine_entrance";   // the mine entrance (front view only), layer group mine
    static readonly List<int[]> minesAt = new List<int[]>();   // the mines' doors (core px), road targets
    public static double LampLen = 11, LampStrength = 0.9;
    public static bool StreetLamps = false;   // street lamps on the village roads (user choice: off; the code stays for later)
    static readonly string[][] SpecialFamilies =
    {
        new[]{ "buildings/thatched_inn", "buildings/lvx_thatched_inn_low_eaves", "buildings/lvx_thatched_inn_crosswing", "buildings/lvx_thatched_inn_loft" },
        new[]{ "buildings/village_smithy", "buildings/lvx_village_smithy_forge_wing", "buildings/lvx_village_smithy_courtyard", "buildings/lvx_village_smithy_high_flue" },
        new[]{ "buildings/stone_bell_chapel", "buildings/lvx_stone_bell_chapel_spire", "buildings/lvx_stone_bell_chapel_bell_wall", "buildings/lvx_stone_bell_chapel_apse_parapet" },
        new[]{ "buildings/lakeside_boathouse", "buildings/lvx_lakeside_boathouse_jetty", "buildings/lvx_lakeside_boathouse_slipway", "buildings/lvx_lakeside_boathouse_loft_annex" },
    };
    static readonly string[] LampNames = { "lamps/lvx_lamp_timber_off", "lamps/lvx_lamp_stone_column_off", "lamps/lvx_lamp_ornate_iron_off", "lamps/lvx_lamp_twin_lantern_off" };
    static int DistSq0(object[] b, int[] v) { int dx = (int)b[2] - v[0], dy = (int)b[3] - v[1]; return dx * dx + dy * dy; }
    internal static int SpecialFamily(string name)   // 0 inn, 1 smithy, 2 chapel, 3 boathouse, -1 not special
    {
        if (name.IndexOf("thatched_inn", StringComparison.Ordinal) >= 0) return 0;
        if (name.IndexOf("village_smithy", StringComparison.Ordinal) >= 0) return 1;
        if (name.IndexOf("stone_bell_chapel", StringComparison.Ordinal) >= 0) return 2;
        if (name.IndexOf("lakeside_boathouse", StringComparison.Ordinal) >= 0) return 3;
        return -1;
    }
    public static bool StaticClouds = false;
    // false: skip the pictures only people look at (3x previews, night/rain previews, the 16 condition shots and their
    // grid). Nothing else depends on them; the live Unity viewer draws time and weather in the shader instead.
    public static bool Previews = true;
    // ---------- moving clouds (game side): water mask + a tileable cloud texture ----------
    // The clouds themselves are never drawn. The game scrolls cloud_tile over the map: on land it darkens (shadow),
    // on water (mask) it lightens faintly (reflection). Both use the same texture, so shadow and reflection move together.
    // ---------- object layers (for game engines): terrain without objects + every building and tree on its own ----------
    // The flat map stays the reference picture. Drawing layer_terrain_native.png, then every object in `order` (draw
    // order) at (x, y), gives back the sharp lake_map_native.png pixel for pixel. Pixels an object lost to an object
    // drawn later stay transparent in it: that later object always covers the spot. A clump's outline ring belongs to
    // the object it outlines. Ground-level things (roads, bridges, the manor court) stay in the terrain.
    struct ObjInfo { public string name; public int angle, variant, footX, footY; }
    // drop shadows, light from the upper left: an object's whole outline moved this many px right and down
    public static int ObjShadow = 2, CastleShadow = 4, MineShadow = 4;
    // Unity puts the map together itself from whole sprites (src/Unity/DotMapCompose.cs): it takes the ground as it is
    // just before the objects pass (with its masks) and every draw step of that pass in order, and repeats the rest.
    // KeepCompose on: Build leaves them in LastCompose (the host takes them before ReleaseState). The picture is the same.
    public static bool KeepCompose = false;
    // the host puts the layers together itself (Unity's DotMapCompose) and drops the core's terrain, roads, atlas and
    // occluder pictures unseen: SaveLayers leaves them out (the tables, roads.csv, lights.csv and the places, are still made)
    public static bool SkipCutLayers = false;
    public static ComposeData LastCompose;
    public class ComposeOp
    {
        public int type;          // 0 stamp (name, angle, x, y in core px, variant, ruin), 1 bridge (b), 2 court (x0, y0, x1, y1)
        public string name; public int angle, x, y, variant; public bool ruin;
        public double[] b; public int x0, y0, x1, y1;
    }
    public class ComposeData
    {
        public int W, H, OX, OY;                      // native map size, the core's offset (core px)
        public int[] floor; public byte[] kind;       // the ground (ARGB) and its kinds (0 land, 1 water, 2 plaza, 3 path, 4 clearing)
        public bool[] roadEdge, stamped, sunShadow, treeMask;
        public List<int> keepCols;                    // colours no palette set reduces (the ruined village's faded ground)
        public List<ComposeOp> ops = new List<ComposeOp>();
    }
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
        if (!SkipCutLayers) {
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
        }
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
        if (!SkipCutLayers) {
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
        }
        var ls = new System.Text.StringBuilder();
        ls.Append("# Dot Map Maker light sources. kind 0: a visible window (x,y = the window pixel, angle = facing). kind 1: a hidden wall's\n");
        ls.Append("# window (light leaves x,y along dirx,diry at strength; rx0..ry1 = its building's box, unlit). x,y,rx0..ry1 are relative to\n");
        ls.Append("# the owner's foot (order = owner object); absX,absY = the source on the map as generated. kind 2: a street lamp's glass\n");
        ls.Append("# pixel (a round pool of light, strength = its brightness).\n");
        ls.Append("order,kind,x,y,angle,dirx,diry,strength,rx0,ry0,rx1,ry1,absX,absY\n");
        var lci = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var e in LightEmitters(true))
        {
            int o = (int)e[11]; if (o <= 0 || o > objInfos.Count) continue; var fo = objInfos[o - 1];
            ls.Append(o).Append(',').Append((int)e[0]).Append(',').Append(e[1] - fo.footX).Append(',').Append(e[2] - fo.footY).Append(',').Append((int)e[3]).Append(',')
              .Append(e[4].ToString(lci)).Append(',').Append(e[5].ToString(lci)).Append(',').Append(e[6].ToString(lci)).Append(',')
              .Append(e[0] > 0.5 && e[0] < 1.5 ? (e[7] - fo.footX).ToString(lci) : "0").Append(',').Append(e[0] > 0.5 && e[0] < 1.5 ? (e[8] - fo.footY).ToString(lci) : "0").Append(',')
              .Append(e[0] > 0.5 && e[0] < 1.5 ? (e[9] - fo.footX).ToString(lci) : "0").Append(',').Append(e[0] > 0.5 && e[0] < 1.5 ? (e[10] - fo.footY).ToString(lci) : "0").Append(',')
              .Append(e[1]).Append(',').Append(e[2]).Append('\n');
        }
        Img.SaveText(System.IO.Path.Combine(dir, "layer_lights.csv"), ls.ToString());
        // the table: one row per object, in draw order
        var sb = new System.Text.StringBuilder();
        sb.Append("# Dot Map Maker object layer: native px, origin = top-left of the map. Draw the terrain, then the objects by order.\n");
        sb.Append("# x,y,w,h = the object's box on the map; atlasX,atlasY = the same box in layer_objects_atlas.png; footX,footY = where it stands.\n");
        sb.Append("# group: manor = a building of the manor (its court, towers, keep and hall), special = an inn, smithy, chapel or boathouse, mine = a mine entrance, house = any other building, tree, lamp.\n");
        sb.Append("# village: the village (1-based, in layout order) a building belongs to; -1 = the castle's (the houses outside its gate); 0 = none (the castle, mines, trees, the hand-made map).\n");
        sb.Append("order,kind,name,angle,variant,x,y,w,h,footX,footY,atlasX,atlasY,group,village\n");
        for (int k = 1; k <= n; k++)
        {
            if (bx1[k] < 0) continue; var o = objInfos[k - 1];
            string kindName = o.name.StartsWith("buildings", StringComparison.Ordinal) ? "building" : o.name.StartsWith("vegetation", StringComparison.Ordinal) ? "tree" : o.name.StartsWith("lamps/", StringComparison.Ordinal) ? "lamp" : "object";
            int cxm = o.footX * 2 - OX, cym = o.footY * 2 - OY;   // foot in core px
            string group = kindName != "building" ? kindName : o.name == MineName ? "mine" : ruinFeet.Contains(o.footY * 100000 + o.footX) ? "ruin" : (Math.Abs(cxm - manorX) <= 31 && cym >= manorY - 20 && cym <= manorY + 24) ? "manor" : specialFeet.Contains(o.footY * 100000 + o.footX) ? "special" : "house";
            int village; if (kindName != "building" || !villageOfFoot.TryGetValue(o.footY * 100000 + o.footX, out village)) village = 0;
            sb.Append(k).Append(',').Append(kindName).Append(',').Append(o.name).Append(',').Append(o.angle).Append(',').Append(o.variant).Append(',')
              .Append(bx0[k]).Append(',').Append(by0[k]).Append(',').Append(bx1[k] - bx0[k] + 1).Append(',').Append(by1[k] - by0[k] + 1).Append(',')
              .Append(o.footX).Append(',').Append(o.footY).Append(',').Append(ax[k]).Append(',').Append(ay[k]).Append(',').Append(group).Append(',').Append(village).Append('\n');
        }
        Img.SaveText(System.IO.Path.Combine(dir, "layer_objects.csv"), sb.ToString());

        // the places and their names (user choice: every map names its castle, villages and mines at random, no two alike)
        var mineFeet = new List<int[]>();
        for (int k = 1; k <= n; k++) if (bx1[k] >= 0 && objInfos[k - 1].name == MineName) mineFeet.Add(new[]{ objInfos[k - 1].footX, objInfos[k - 1].footY });
        var names = new PlaceNamer(NoiseSalt * 29 + 3 + VillageSeed * 7);   // (new villages, new names)
        var vs = new System.Text.StringBuilder();
        vs.Append("# Dot Map Maker places: the castle, every village (number = layer_objects.csv column village) and every mine (in draw order).\n");
        vs.Append("# x,y = its centre (castle, village) or foot (mine), native px from the top-left; ruined = the ruined village.\n");
        vs.Append("kind,number,name,x,y,ruined\n");
        vs.Append("castle,0,").Append(names.Castle()).Append(',').Append((manorX + OX) / 2).Append(',').Append((manorY + OY) / 2).Append(",0\n");
        for (int i = 0; i < villageCentres.Count; i++)
        {
            var v = villageCentres[i]; bool dead = ruinArea != null && ruinArea[0] == v[0] && ruinArea[1] == v[1];
            vs.Append("village,").Append(i + 1).Append(',').Append(names.Village()).Append(',').Append((v[0] + OX) / 2).Append(',').Append((v[1] + OY) / 2).Append(',').Append(dead ? 1 : 0).Append('\n');
        }
        for (int i = 0; i < mineFeet.Count; i++)
            vs.Append("mine,").Append(i + 1).Append(',').Append(names.Mine()).Append(',').Append(mineFeet[i][0]).Append(',').Append(mineFeet[i][1]).Append(",0\n");
        Img.SaveText(System.IO.Path.Combine(dir, "layer_villages.csv"), vs.ToString());
    }

    public static void SaveCloudData(string dir)
    {
        var mask = new int[W * 2 * H * 2];
        // white = open water; green (red 0, so water readers that look at red ignore it) = a tree is the top pixel there
        // (rain on leaves glints instead of splashing); black = anything else
        for (int y = 0; y < H * 2; y++) for (int x = 0; x < W * 2; x++)
        {
            int i = (y / 2) * W + x / 2; bool w = kind[i] == 1 && !stamped[i];
            mask[y * W * 2 + x] = w ? unchecked((int)0xFFFFFFFF) : TreeTop(i) ? unchecked((int)0xFF00FF00) : unchecked((int)0xFF000000);
        }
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
            int lvl = v > 0.58 ? 255 : v > 0.49 ? 128 : 0;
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
    static bool[] bridgePx = new bool[0];   // bridge deck and side pixels: never outlined (user choice)
    static readonly List<int> bridgeRefl = new List<int>();   // bridge reflection pixels, painted again after ReducePalette
    // The day map with every daylight drop shadow lifted: each shadowed ground pixel takes the colour of the nearest
    // unshadowed ground of the same kind. Used wherever the sun isn't the light: night, rain, and any pixel lit by a
    // window (a lamp can't leave the sun's shadow on the spot it lights).
    // the outline rings (OutlineClusters): not ground, so a shadow pixel beside one never takes its colour at night
    static bool[] ringMask = new bool[0];
    static int[] SunlessGround()
    {
        var o = (int[])px.Clone(); var ring = ringMask.Length == W * H ? ringMask : new bool[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int j = y * W + x; if (!sunShadow[j] || stamped[j]) continue;
            bool found = false;
            for (int r = 1; r <= 8 && !found; r++)
                for (int dy = -r; dy <= r && !found; dy++) for (int dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                    int nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                    int n = ny * W + nx; if (sunShadow[n] || stamped[n] || ring[n] || kind[n] != kind[j]) continue;   // (a ring is the object's dark outline, not ground: taking it drew the shadow again in outline colour at night)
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
    internal static int Lift(int c, double k) { int r = Math.Min(255, (int)(R(c) * k)), g = Math.Min(255, (int)(G(c) * k)), b = Math.Min(255, (int)(B(c) * k)); return unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b; }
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
    internal static int Darker(int c) { int d; if (!darkCache.TryGetValue(c, out d)) { d = Nearest(Mul(c, 0.7)); darkCache[c] = d; } return d; }

    // ---------- fields ----------
    static readonly int[][] Fields = { new[]{ 236, 268, 262, 284 }, new[]{ 250, 236, 282, 252 }, new[]{ 560, 318, 596, 336 }, new[]{ 30, 150, 60, 170 }, new[]{ 600, 196, 630, 214 } }; // x0,y0,x1,y1
    static readonly int[][] FieldCols = { new[]{ C("#6b5a3a"), C("#857048") }, new[]{ C("#58603f"), C("#6c7449") }, new[]{ C("#7a6a45"), C("#958256") } };
    static bool InField(int x, int y) { return !RandomLayout && FieldId(x, y) >= 0; }
    static int FieldId(int x, int y) { for (int k = 0; k < Fields.Length; k++) { var f = Fields[k]; int skew = (y - f[1]) / 3; if (x >= f[0] + skew && x <= f[2] + skew && y >= f[1] && y <= f[3]) return k; } return -1; }

    // ---------- pixel rules: one fixed palette, no stray single pixels ----------
    static List<int> master;
    internal static List<int> MasterPalette { get { return master; } }   // (Unity's live ground: Nearest on the same palette)
    static void BuildMaster()
    {
        master = new List<int>();
        Action<int[]> add = a => { foreach (var c in a) if (!master.Contains(c)) master.Add(c); };
        add(Water); add(Ground); add(Grass); add(PathC); add(Stone); add(Roof); add(Wall);
        foreach (var t in Trees) add(t);
        foreach (var f in FieldCols) add(f);
        add(new[]{ Mud, Bank, Sand, Sand2, C("#3d382e"), C("#55503f"), C("#a7b0bd"), C("#8d98a6"), C("#2c2a2a"), C("#3a2a22"), C("#2f3540"), C("#5a3a26"), C("#3b271b"), C("#c9c4b6"), C("#2c3a35"), C("#393b30"), C("#45473a") });
    }
    internal static int Nearest(int c)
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
        double r = Hash(x, y, 56);   // no leafless trees (the pack's dead_tree is never used)
        int s = (int)sp;
        if (r > 0.9) s = s >= 2 ? (s == 2 ? 3 : 2) : (s == 0 ? 1 : 0); // a little variety inside a clump, same family
        return s == 0 ? "vegetation/tree_dark_green" : s == 1 ? "vegetation/tree_teal" : s == 2 ? "vegetation/tree_gold" : "vegetation/tree_small_ochre";
    }
    // whole image to one palette of n real colours (k-means on the colours used, centres snapped to existing colours)
    // terrain 24 colours, trees 36 colours; building colours are kept as drawn (walls/roofs must not drift into tree colours)
    // buildings get their own small set, so walls never become tree colours. Each special family on the map (inn,
    // smithy, chapel, boathouse: their own stone, brick and thatch) adds 3 colours, the lamps 2; without them it stays 8
    static void ReducePalette(int n)
    {
        int fams = 0; for (int f = 0; f < 4; f++) if ((specialFamilies & (1 << f)) != 0) fams++;
        ReduceSet(14, 0); ReduceSet(28, 1); ReduceSet(8 + 3 * fams + (lampCols.Count > 0 ? 2 : 0) + ((specialFamilies & 16) != 0 ? 3 : 0), 2);   // a mine adds 3
    }
    static void ReduceSet(int n, int set)
    {
        var count = new Dictionary<int, int>(); foreach (var c in px) { int v; count.TryGetValue(c, out v); count[c] = v + 1; }
        var cols = new List<int>();
        foreach (var k in count.Keys)
        {
            int s = castleCols.Contains(k) ? 3 : bldCols.Contains(k) || lampCols.Contains(k) ? 2 : (spriteCols.Contains(k) ? 1 : 0);   // 3: the castle's, no set reduces it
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
    static readonly int MineDoorCol = unchecked((int)0xFF252725); // the mine's lit opening (its #302E29 is the threshold's shadow, which stays dark)
    // Light follows the direction the windows face: a cone thrown onto the ground in front of the wall,
    // fading with distance; the building behind the window gets only a 1px glow. Intensity is stepped (pixel art).
    public static double LightLen = 13, LightSpread = 0.55, LightGain = 0.8;   // LightGain: the windows' light around them (user: a little weaker), not the window pixel itself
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
            list.Add(new double[]{ 0, windows[n] % W, windows[n] / W, windowAng[n], 0, 0, objInfos[windowObj[n] - 1].name.StartsWith("buildings/castle_", StringComparison.Ordinal) ? 1 : 0, 0, 0, 0, 0, windowObj[n] });   // [6] = 1: lights its own front only (the castle's back and front were split so their lights stay apart)
        }
        // windows / doors on the walls the camera does not see: their light falls on the ground beside and behind the
        // building. The walls follow the building's angle (user choice: 8 directions): a building square to the screen
        // (0 / 90 / 180 / 270) has hidden walls facing left, right and up; a turned one (45 / 135 / 225 / 315) up-left and
        // up-right (its down-left and down-right walls are seen: their windows are pixels). Each wall gets one with
        // some probability; the light leaves the middle of that wall of the box (for a turned one, of the diamond in it).
        foreach (var r in bRects)
        {
            int bx0 = r[0], by0 = r[1], bx1 = r[2], by1 = r[3], seed = r[4], owner = r[5];
            int midY = (by0 + by1) / 2 + 1, midX = (bx0 + bx1) / 2;
            int a0 = ((r[7] % 360) + 360) % 360 / 45 * 45;
            bool turned = (a0 / 45) % 2 == 1;
            const double D = 0.70710678118654757;   // 1 / sqrt(2)
            string bname = objInfos[owner - 1].name;
            var hidden = bname.StartsWith("buildings/", StringComparison.Ordinal) ? HiddenWallLights(bname.Substring("buildings/".Length), a0, bx0, by0, bx1, by1, r[6] != 0) : null;
            if (hidden != null)
            {
                foreach (var hl in hidden) list.Add(new double[]{ 1, hl[0], hl[1], 0, hl[2], hl[3], hl[4], bx0, by0, bx1, by1, owner });
                continue;
            }
            // a picture with one view only (the castle's pieces): its hidden walls are not known, some get a light at random
            if (!turned)
            {
                if (Hash(seed, 1, 301) < 0.75) list.Add(new double[]{ 1, bx0 - 1, midY, 0, -1, 0, 0.75, bx0, by0, bx1, by1, owner });
                if (Hash(seed, 2, 302) < 0.75) list.Add(new double[]{ 1, bx1 + 1, midY, 0, 1, 0, 0.75, bx0, by0, bx1, by1, owner });
                if (r[6] == 0 && Hash(seed, 3, 303) < 0.6) list.Add(new double[]{ 1, midX, by0 - 1, 0, 0, -1, 0.55, bx0, by0, bx1, by1, owner });
            }
            else if (r[6] == 0)
            {
                int qy = (by0 + midY) / 2 - 1;
                if (Hash(seed, 4, 304) < 0.65) list.Add(new double[]{ 1, (bx0 + midX) / 2 - 1, qy, 0, -D, -D, 0.6, bx0, by0, bx1, by1, owner });
                if (Hash(seed, 5, 305) < 0.65) list.Add(new double[]{ 1, (midX + bx1) / 2 + 1, qy, 0, D, -D, 0.6, bx0, by0, bx1, by1, owner });
            }
        }
        // kind 2 = a street lamp's glass pixel: a round pool of light (covered glass gives none, like a window)
        for (int n = 0; n < lampLight.Count; n++)
        {
            if (!includeCovered && objId[lampLight[n]] != lampLightObj[n]) continue;
            list.Add(new double[]{ 2, lampLight[n] % W, lampLight[n] / W, 0, 0, 0, LampStrength, 0, 0, 0, 0, lampLightObj[n] });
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
    public static double[] ComputeLightMap(int w, int h, List<double[]> emitters, byte[] occ) { return ComputeLightMap(w, h, emitters, occ, null); }
    // top: which object shows at each pixel (0 = ground), the same ids as the emitters' owners [11]; needed by own-light
    // windows (the castle's) to keep to their own object. Without it they behave like the others.
    public static double[] ComputeLightMap(int w, int h, List<double[]> emitters, byte[] occ, int[] top)
    {
        var I = new double[w * h];
        foreach (var e in emitters)
        {
            if (e[0] > 1.5)
            {
                // a lamp: the glass itself shines (1), the ground around it gets a round pool, squashed for the oblique view
                int x0 = (int)e[1], y0 = (int)e[2]; if (x0 < 0 || y0 < 0 || x0 >= w || y0 >= h) continue;
                I[y0 * w + x0] = Math.Max(I[y0 * w + x0], 1.0);
                int R0 = (int)LampLen + 2;
                for (int dy = -R0; dy <= R0; dy++) for (int dx = -R0; dx <= R0; dx++)
                {
                    int x = x0 + dx, y = y0 + dy; if ((dx == 0 && dy == 0) || x < 0 || y < 0 || x >= w || y >= h) continue;
                    double v; if (!LampPool(dx, dy, e[6], out v)) continue;
                    v *= LightPass(occ, w, h, x0, y0, x, y, 1); if (v <= 0) continue;
                    int j = y * w + x; I[j] = Math.Max(I[j], v);
                }
                continue;
            }
            if (e[0] < 0.5)
            {
                int x0 = (int)e[1], y0 = (int)e[2], ang = (int)e[3]; if (x0 < 0 || y0 < 0 || x0 >= w || y0 >= h) continue; int i0 = y0 * w + x0;
                // facing on screen: front (0) = down; +45 = down-right; 315 = down-left; 90/270 = sideways; 135..225 = away (little light)
                double fx, fy, strength; WindowFacing(ang, out fx, out fy, out strength);
                I[i0] = Math.Max(I[i0], 1.0);
                bool own = e[6] > 0.5 && top != null; int owner = (int)e[11];   // own-light: lights its own object and the ground, never another object
                int k0, ox, oy; WindowExit(occ, top, w, h, x0, y0, fx, fy, e[6] > 0.5, own, owner, out k0, out ox, out oy);
                int R0 = (int)LightLen + 2 + k0;   // the pool fades from where the light leaves the facade, so it reaches k0 further
                for (int dy = -2; dy <= R0; dy++) for (int dx = -R0; dx <= R0; dx++)
                {
                    int x = x0 + dx, y = y0 + dy; if (x < 0 || y < 0 || x >= w || y >= h) continue; int j = y * w + x;
                    if (own && occ[j] == 2 && top[j] != owner) continue;   // another object's wall (the castle's other piece): no light
                    double v; bool wall, past1, pastK0, fromExit;
                    if (!WindowCone(dx, dy, fx, fy, k0, out v, out wall, out past1, out pastK0, out fromExit)) continue;
                    if (wall && occ[j] == 2) v *= 0.3;              // its own wall (the facade below the window)
                    v *= strength;
                    // something stands between the light and this pixel: past the facade, traced from where the light leaves it
                    if (e[6] > 0.5 && pastK0 && occ[j] == 2) continue;   // own-light windows (the castle's pieces): no light on any other building's wall
                    if (past1) v *= fromExit ? (e[6] > 0.5 ? LightPassHigh(occ, w, h, ox, oy, x, y) : LightPass(occ, w, h, ox, oy, x, y, 1)) : (occ[j] == 2 ? 1 : LightPass(occ, w, h, x0, y0, x, y, 3));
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
                    int j0 = y * w + x; if (occ[j0] == 2 && x >= bx0 && x <= bx1 && y >= by0 && y <= by1) continue;   // not on its own building (the ground in its box is lit)
                    double v; if (!SideCone(dx, dy, fx, fy, len, e[6], out v)) continue;
                    int t = LightTrees(occ, w, h, ex, ey, x, y, 1, bx0, by0, bx1, by1); if (t < 0) continue;
                    v *= PassOf(t); if (v <= 0) continue;
                    int j = y * w + x; I[j] = Math.Max(I[j], v);
                }
            }
        }
        // step the intensity into a few bands
        for (int j = 0; j < I.Length; j++) I[j] = Band(I[j]);
        return I;
    }
    // ---- the pieces of ComputeLightMap, shared with Unity's GPU light pass (DotMapLightsGpu builds its tables from them,
    // so both give the same light bit for bit) ----
    internal static readonly double[] Bands = { 0, 0.1, 0.22, 0.4, 0.62, 1.0 };
    internal static int BandIndex(double v) { return v >= 0.95 ? 5 : v >= 0.6 ? 4 : v >= 0.38 ? 3 : v >= 0.18 ? 2 : v >= 0.07 ? 1 : 0; }
    internal static double Band(double v) { return Bands[BandIndex(v)]; }
    // a window's facing on screen: front (0) = down; +45 = down-right; 315 = down-left; 90/270 = sideways; 135..225 = away
    internal static void WindowFacing(int ang, out double fx, out double fy, out double strength)
    {
        double rad = ang * Math.PI / 180.0; fx = DSin(rad); fy = DCos(rad);
        strength = fy < -0.2 ? 0.35 : 1.0; // windows facing away from the camera spill little visible light
        if (fy < 0) fy = 0.25;              // still cast toward the viewer side a bit
        double len = Math.Sqrt(fx * fx + fy * fy); fx /= len; fy /= len;
    }
    // where the light leaves the facade: step from the window along its facing until the first pixel that is not building
    // (a window high on a tall wall first crosses its own wall; that wall must not swallow the light meant for the ground
    // in front, so the cone is traced from here). The castle is tall (high): up to 48 px of wall; its windows (own) cross
    // only their own object's wall (the castle's front wall is another object). No window crosses another building.
    internal static void WindowExit(byte[] occ, int[] top, int w, int h, int x0, int y0, double fx, double fy, bool high, bool own, int owner, out int k0, out int ox, out int oy)
    {
        k0 = 0; ox = x0; oy = y0;
        int kMax = high ? 48 : 16;
        for (int k = 1; k <= kMax; k++)
        {
            int xx = x0 + (int)NetRound(fx * k), yy = y0 + (int)NetRound(fy * k);
            if (xx < 0 || yy < 0 || xx >= w || yy >= h) break;
            ox = xx; oy = yy; k0 = k; if (occ[yy * w + xx] != 2 || (top != null && top[yy * w + xx] != owner)) break;   // (another building's wall touching it is not its facade: the light never crosses it)
        }
    }
    // a window's light at (dx, dy) from it, before its own wall (wall: x 0.3 where that pixel is building), its strength and
    // what stands in between (past1: anything to pass; pastK0: beyond the facade; fromExit: traced from where the light
    // leaves the facade, from its last pixel on: the row where it leaves stayed dark, a gap between a tall house and its
    // light). false: no light there.
    internal static bool WindowCone(int dx, int dy, double fx, double fy, int k0, out double v, out bool wall, out bool past1, out bool pastK0, out bool fromExit)
    {
        double along = dx * fx + dy * fy, lat = Math.Abs(dx * fy - dy * fx);
        v = 0; wall = false; past1 = along > 1; pastK0 = along > k0; fromExit = along > k0 - 1;
        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) <= 1) { v = 0.6 * LightGain; return true; }   // glow right around the window
        if (along <= 0) return false;                                            // nothing behind the wall
        double half = 1.0 + along * LightSpread; if (lat > half + 0.5) return false;
        // brightness falls off from the facade's foot, not the window: a window high on a wall still lays its bright pool
        // on the ground in front of the building (at most 0.92: only a window pixel itself reaches the lit-window band)
        v = Math.Min(0.92, 1 - Math.Max(0, along - k0 + 1) / LightLen) * (lat > half - 0.5 ? 0.6 : 1.0) * LightGain;
        if (v <= 0) return false;
        wall = along < Math.Max(3, k0 + 0.5);
        return true;
    }
    // a hidden wall's window (side or back): (fx, fy) its normalized direction, len its reach, strength its e[6]
    internal static bool SideCone(int dx, int dy, double fx, double fy, double len, double strength, out double v)
    {
        v = 0;
        double along = dx * fx + dy * fy, lat = Math.Abs(dx * fy - dy * fx); if (along <= 0) return false;
        double half = 1.0 + along * LightSpread; if (lat > half + 0.5) return false;
        v = (1 - along / len) * (lat > half - 0.5 ? 0.6 : 1.0) * strength * LightGain; return v > 0;
    }
    // a street lamp's round pool, squashed for the oblique view
    internal static bool LampPool(int dx, int dy, double strength, out double v)
    {
        v = 0; double d = Math.Sqrt(dx * dx + dy * dy * 1.96); if (d >= LampLen) return false;
        v = (1 - d / LampLen) * strength; return true;
    }
    // what LightPass / LightPassHigh give after `trees` tree pixels in the way (none blocked)
    internal static double PassOf(int trees)
    {
        double pass = 1; for (int k = 0; k < trees; k++) pass *= TreeLeak;
        return trees > 0 ? Math.Min(pass, TreeLeakMax) : pass;
    }

    public static void SaveLights(string dir)
    {
        sunless = SunlessGround();
        var I = ComputeLightMap(W, H, LightEmitters(false), LightOccluders(), objId);
        lightI = I;
        int warm = C("#ffc070");
        // export: light map for an additive layer in the game (RGB = warm light, A = intensity)
        var lights = new int[W * 2 * H * 2];
        for (int y = 0; y < H * 2; y++) for (int x = 0; x < W * 2; x++) { double v = I[(y / 2) * W + x / 2]; lights[y * W * 2 + x] = ((int)(v * 255) << 24) | (warm & 0xFFFFFF); }
        Img.Save(System.IO.Path.Combine(dir, "lake_map_lights_1x.png"), W * 2, H * 2, lights);
        // previews: the map darkened, then lit by the light map (surfaces keep their own texture, tinted warm)
        if (Previews) foreach (var mode in new[] { "rain", "night" })
        {
            double dark = mode == "rain" ? 0.42 : 0.74; int tint = mode == "rain" ? C("#1e2836") : C("#0d1222"); double li = mode == "rain" ? 0.85 : 1.0;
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
    // How much light gets from the source to the target pixel: march between them. Another building (or the far side of
    // this one) stops it (0). Leaves let a little through: each tree pixel passes TreeLeak of it, and light that went
    // through any leaves keeps TreeLeakMax at most, so a thin edge or a gap between crowns leaks a faint glow while a
    // thick wood stays dark. The object in the way is still lit on its facing side. skipNear: the source's own wall.
    public static double TreeLeak = 0.7, TreeLeakMax = 0.6;
    // light from high up (the castle's windows): passes over the lower buildings, only tree crowns filter it
    static double LightPassHigh(byte[] occ, int w, int h, int x0, int y0, int x1, int y1)
    {
        int dx = x1 - x0, dy = y1 - y0, n = Math.Max(Math.Abs(dx), Math.Abs(dy)); if (n <= 1) return 1;
        double pass = 1; bool leaves = false;
        for (int k = 1; k < n; k++)
        {
            int x = x0 + (int)NetRound(dx * k / (double)n), y = y0 + (int)NetRound(dy * k / (double)n);
            if (x < 0 || y < 0 || x >= w || y >= h) break;
            if (occ[y * w + x] == 1) { pass *= TreeLeak; leaves = true; }
        }
        return leaves ? Math.Min(pass, TreeLeakMax) : pass;
    }
    static double LightPass(byte[] occ, int w, int h, int x0, int y0, int x1, int y1, int skipNear)
    {
        int t = LightTrees(occ, w, h, x0, y0, x1, y1, skipNear, 1, 1, 0, 0);
        return t < 0 ? 0 : PassOf(t);
    }
    // The march behind LightPass: how many tree pixels the light went through on its way (each passes TreeLeak), or -1
    // when nothing arrives. Another building in the way stops it (the source's own wall, the first steps, does not).
    // An object the light falls on (user choice; the camera looks down at a slant from below): light going down the
    // screen meets the object's far side, so only the pixel where it comes in (its rim facing the light) is lit; light
    // going up meets the side the camera sees, so it spreads into the object, up to FaceDepth (8) px straight up and
    // fewer the more it goes sideways (depth d allowed while d < 1 + (FaceDepth - 1) * up, up = -dy / distance; in whole
    // numbers, so the GPU gives the same). The pixels of that object (the run of object pixels right before the target)
    // are its face, not leaves in the way: they do not dim it. Leaves in the way let light through only where the light
    // shows on them all the way through (FaceLit of the run), so no lit ground ever lies behind a dark crown (user: the
    // light looked far from its house). A hidden wall's light starts inside its building's box (bx0..by1, inclusive;
    // empty when bx0 > bx1): that building's own pixels there are no obstacle.
    public const int FaceDepth = 8;
    internal static int LightTrees(byte[] occ, int w, int h, int x0, int y0, int x1, int y1, int skipNear, double bx0, double by0, double bx1, double by1)
    {
        int dx = x1 - x0, dy = y1 - y0, n = Math.Max(Math.Abs(dx), Math.Abs(dy)); if (n <= 1) return 0;
        int trees = 0, run = 0, runTrees = 0; bool runBuilding = false;
        for (int k = skipNear; k < n; k++)
        {
            int x = x0 + (int)NetRound(dx * k / (double)n), y = y0 + (int)NetRound(dy * k / (double)n);
            if (x < 0 || y < 0 || x >= w || y >= h) break;
            if (x == x1 && y == y1) break;
            byte o = occ[y * w + x];
            if (o == 2 && (k <= skipNear + 1 || (x >= bx0 && x <= bx1 && y >= by0 && y <= by1))) o = 0;   // the source's own wall
            if (o == 0)
            {
                if (run > 0) { if (runBuilding || !FaceLit(run - 1, dx, dy)) return -1; trees += runTrees; }   // passed an object: a building stops it, leaves lit through dim it
                run = 0; runTrees = 0; runBuilding = false; continue;
            }
            run++; if (o == 1) runTrees++; else runBuilding = true;
        }
        if (run > 0)
        {
            if (occ[y1 * w + x1] == 0) { if (runBuilding || !FaceLit(run - 1, dx, dy)) return -1; trees += runTrees; }   // ground just past an object
            else if (!FaceLit(run, dx, dy)) return -1;                                        // too deep into the object it lights
        }
        return trees;
    }
    // light that came d pixels into an object along (dx, dy) still shows there (see LightTrees)
    internal static bool FaceLit(int d, int dx, int dy)
    {
        if (d <= 0) return true;
        if (dy >= 0) return false;
        long a = d - 1; return a * a * ((long)dx * dx + (long)dy * dy) < (long)(FaceDepth - 1) * (FaceDepth - 1) * dy * dy;
    }
    // ---------- condition shots: time of day x weather, with lights and a cloud-shadow snapshot ----------
    static double[] lightI;
    // how strong the objects' daylight drop shadows show at a darkness (time + weather, the grade's darken amount):
    // full in bright daylight, fading as it grows dark, gone before night; in four steps (pixel art: no smooth fade).
    // DotMapAtmosphere.ShadowShare is the same rule (_DM_Light.y)
    internal static double SunShadowShare(double dark)
    {
        double s = 1 - (dark - 0.04) / 0.3; if (s < 0) s = 0; if (s > 1) s = 1;
        return Math.Floor(s * 4 + 0.5) / 4;
    }
    public static void SaveConditions(string dir)
    {
        const int T = 256; var cl = new int[T * T];
        for (int y = 0; y < T; y++) for (int x = 0; x < T; x++)
        {
            double v = 0, amp = 0.5, n = 0; int per = 4;
            for (int o = 0; o < 4; o++) { v += TileNoise(x * per / (double)T, y * per / (double)T, per, 700 + o) * amp; n += amp; amp *= 0.5; per *= 2; }
            v /= n; cl[y * T + x] = v > 0.58 ? 2 : v > 0.49 ? 1 : 0;
        }
        if (sunless == null) sunless = SunlessGround();
        string[] times = { "morning", "day", "dusk", "night" }; string[] weathers = { "sunny", "cloudy", "rain", "mist", "snow" };
        // time: tint colour, tint amount, darkness, light strength
        int[] tTint = { C("#ffd2a0"), C("#ffffff"), C("#ff8048"), C("#0d1222") };
        double[] tAmt = { 0.1, 0.0, 0.2, 0.0 }, tDark = { 0.0, 0.0, 0.18, 0.74 }, tLight = { 0.0, 0.0, 0.55, 1.0 };
        int nw = weathers.Length, shotW = W, shotH = H; var grid = new int[shotW * nw * shotH * 4];
        for (int ti = 0; ti < 4; ti++) for (int wi = 0; wi < nw; wi++)
        {
            string wth = weathers[wi]; var o = new int[W * H];
            double desat = wth == "cloudy" ? 0.3 : wth == "rain" ? 0.4 : wth == "mist" ? 0.35 : wth == "snow" ? 0.3 : 0;
            double wDark = wth == "cloudy" ? 0.2 : wth == "rain" ? 0.3 : wth == "mist" ? 0.08 : wth == "snow" ? 0.06 : 0;
            double light = Math.Min(1, tLight[ti] + (wth == "rain" ? 0.45 : wth == "mist" ? 0.25 : wth == "cloudy" ? 0.15 : wth == "snow" ? 0.3 : 0));
            if (ti == 1 && wth != "rain" && wth != "snow") light = 0; // no lights in clear-ish daytime
            double shadowCover = wth == "sunny" ? 1 : wth == "cloudy" ? 2 : 0; // which cloud levels cast shadows (rain/mist: diffuse, none)
            double shadowShare = SunShadowShare(Math.Min(0.88, tDark[ti] + wDark));
            int ox = 37 * (ti * 4 + wi), oy = 19 * (ti * 4 + wi); // different cloud position per shot
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int j = y * W + x;
                double v = lightI != null ? lightI[j] * light : 0;
                // daylight drop shadows only where the sun is the light: not at night, not under rain, not under a lamp;
                // fainter as it grows dark (SunShadowShare: dusk, clouds)
                int c = (ti == 3 || wth == "rain" || wth == "snow" || v > 0) ? sunless[j] : px[j];
                if (c == px[j] && c != sunless[j] && shadowShare < 1) c = Mix(sunless[j], px[j], shadowShare);
                int sc = wth == "snow" && SnowSettles ? SnowCover(x, y, 0.7) : 0; if (sc != 0) c = sc;   // settled snow (70 % in the shots, when on)
                bool water = kind[j] == 1 && !stamped[j]; int lv = cl[((y + oy) % T) * T + ((x + ox) % T)];
                if (shadowCover > 0 && !water && lv >= (shadowCover == 1 ? 2 : 1)) c = Lift(c, lv == 2 ? 0.8 : 0.88);
                if (water && lv > 0 && wth != "rain" && wth != "snow") c = Mix(c, C("#8a96a8"), lv == 2 ? 0.22 : 0.12);
                if (desat > 0) { int l = (R(c) * 30 + G(c) * 59 + B(c) * 11) / 100; c = Mix(c, unchecked((int)0xFF000000) | (l << 16) | (l << 8) | l, desat); }
                if (tAmt[ti] > 0) c = Mix(c, tTint[ti], tAmt[ti]);
                double dark = Math.Min(0.88, tDark[ti] + wDark); if (dark > 0) c = Mix(c, ti == 3 ? tTint[3] : C("#1e2836"), dark);
                if (wth == "mist") c = Mix(c, ti == 3 ? C("#2a3242") : C("#a3abb5"), MistAmount(x, y));
                if (v > 0)
                {
                    int c0 = sc != 0 ? sc : sunless[j];   // lamplight on snow lights the snow
                    if (lightI[j] >= 0.99 && light > 0.3) c = C("#ffe39a");
                    else { int lit = unchecked((int)0xFF000000) | (Math.Min(255, (int)(R(c0) * 1.15 + 24)) << 16) | (Math.Min(255, (int)(G(c0) * 0.98 + 10)) << 8) | Math.Min(255, (int)(B(c0) * 0.62)); c = Mix(c, lit, Math.Min(1, v * 1.25)); }
                }
                if (wth == "rain")
                {
                    int tone, seg; int rd = RainAt(x, y, 0, out tone, out seg);
                    if (rd == 1 || rd == 2 || rd == 4 || rd == 5)
                    {
                        // each drop its own tone; a splash a lighter one (water cooler); near a lamp or window the drop
                        // catches the warm light; a small drop is fainter
                        int dc = rd == 4 ? C("#c9e0e8") : rd == 2 ? Lift(RainTones[tone], 1.15) : RainTones[tone];
                        if (v > 0) dc = Mix(dc, C("#ffcf80"), Math.Min(1, v * 1.2));
                        c = Mix(c, dc, rd == 5 ? 0.42 : rd == 1 ? (seg == 0 ? 0.55 : 0.35) : rd == 4 ? 0.6 : 0.5);
                    }
                    else if (rd == 3) c = Lift(c, 1.3);
                }
                if (wth == "snow")
                {
                    int tone; int sn = SnowAt(x, y, 0, out tone);
                    if (sn > 0)
                    {
                        // a flake in its own tone (falling, or resting a moment where it landed, a little dimmer); warm by a lamp
                        int fc = SnowTones[tone]; if (v > 0) fc = Mix(fc, C("#ffd9a0"), Math.Min(1, v * 1.2));
                        c = Mix(c, fc, sn == 1 ? 0.85 : 0.6);
                    }
                }
                o[j] = c;
            }
            var keep = px; px = o; Save(System.IO.Path.Combine(dir, "cond_" + times[ti] + "_" + wth + ".png"), 1); px = keep;
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) grid[(ti * shotH + y) * (shotW * nw) + wi * shotW + x] = o[y * W + x];
        }
        Img.Save(System.IO.Path.Combine(dir, "cond_grid.png"), shotW * nw, shotH * 4, grid);
    }
    // ---------- rain: drops that land ----------
    // The map is cut into 5x12 px cells; a cell holds one drop (rain density 0.35) with its own landing pixel and phase.
    // Each second a drop falls 36 px down onto its landing pixel (a 1x2 streak, first 0.4 s), then splashes there for
    // 0.25 s in two steps: on water a tiny ring (the landing pixel, then the pixels left and right of it), elsewhere one
    // droplet a row above, only in the first step. A splash on a roof shows on that roof; a drop that lands on a tree
    // doesn't splash, the leaf pixel it hits glints brighter for the first step (3).
    // DotMapAtmosphere.shader draws live rain with the same cells and timing but on a half-pixel grid with the bigger
    // shapes (1x3 streak, ring, two droplets), so it reads finer than the map; its own hash, so not the same drops.
    public const int RainCW = 5, RainCH = 12, RainFall = 36;
    // the drops' four tones: pale blue-grey, steel blue, silver, teal-grey (DotMap/Atmosphere has the same)
    static readonly int[] RainTones = { C("#a9b7cc"), C("#8fa6c4"), C("#d4dde8"), C("#9fbcbc") };
    const double RainDensity = 0.35, RainFallT = 0.4, RainSplashT = 0.25;
    static int FloorDiv(int a, int b) { return a >= 0 ? a / b : -((-a + b - 1) / b); }
    static bool RainDrop(int cx, int cy, double t, out int lx, out int ly, out double ph)
    {
        lx = cx * RainCW + (int)(Hash(cx, cy, 902) * RainCW); ly = cy * RainCH + (int)(Hash(cx, cy, 903) * RainCH);
        double p = t + Hash(cx, cy, 904); ph = p - Math.Floor(p);
        return Hash(cx, cy, 901) < RainDensity;
    }
    // a drop's size from its cell: 1 (a single pixel, half of them, fainter, no splash) or 2 (a two-pixel streak)
    static int RainSize(int cx, int cy) { return Hash(cx, cy, 906) < 0.5 ? 1 : 2; }
    // 0 nothing, 1 a falling drop, 5 a small falling drop (one pixel), 2 a splash on the ground, 3 a glint on leaves,
    // 4 a splash on water, at map pixel (x, y) and time t (s). tone: the drop's own colour (0..3, from its cell); seg: 0
    // the streak's head, 1 its tail.
    static int RainAt(int x, int y, double t, out int tone, out int seg)
    {
        int lx, ly; double ph; int cx = FloorDiv(x, RainCW); tone = 0; seg = 0;
        for (int cy = FloorDiv(y, RainCH); cy <= FloorDiv(y + RainFall, RainCH); cy++)
        {
            if (!RainDrop(cx, cy, t, out lx, out ly, out ph) || lx != x || ph >= RainFallT) continue;
            int head = ly - (int)Math.Floor((1 - ph / RainFallT) * RainFall), len = RainSize(cx, cy);
            if (y <= head && y > head - len) { tone = (int)(Hash(cx, cy, 905) * 4) & 3; seg = head - y; return len == 1 ? 5 : 1; }
        }
        for (int cy = FloorDiv(y - 1, RainCH); cy <= FloorDiv(y + 1, RainCH); cy++)
            for (int cx2 = FloorDiv(x - 2, RainCW); cx2 <= FloorDiv(x + 2, RainCW); cx2++)
            {
                if (!RainDrop(cx2, cy, t, out lx, out ly, out ph) || ph < RainFallT || ph >= RainFallT + RainSplashT) continue;
                if (RainSize(cx2, cy) == 1) continue;   // a small drop doesn't splash
                bool late = ph - RainFallT >= RainSplashT / 2; int dx = Math.Abs(x - lx), dy = y - ly;
                bool inMap = lx >= 0 && ly >= 0 && lx < W && ly < H;
                bool wet = inMap && kind[ly * W + lx] == 1 && !stamped[ly * W + lx];
                if (inMap && !wet && TreeTop(ly * W + lx)) { if (!late && dx == 0 && dy == 0) return 3; continue; }   // leaves: a glint, no splash
                bool hit = wet ? (!late ? dx == 0 && dy == 0 : dx == 1 && dy == 0)
                               : (!late && dx == 0 && dy == -1);
                if (hit) { tone = (int)(Hash(cx2, cy, 905) * 4) & 3; return wet ? 4 : 2; }
            }
        return 0;
    }
    // ---------- snow: flakes that drift down and settle ----------
    // Like the rain, but slow: 4x8 px cells, one flake per cell (density 0.3), a 3 s cycle with its own phase. For 80 %
    // of it the flake drifts down 24 px to its landing pixel, swaying a pixel left and right; then it rests there as a
    // dimmer dot for the rest of the cycle, except on open water, where it melts at once. DotMap/Atmosphere draws the
    // same idea live on the half-pixel grid (bigger flakes, its own hash). tone: the flake's colour (0..2, from its cell).
    public const int SnowCW = 4, SnowCH = 8, SnowFall = 24;
    static readonly int[] SnowTones = { C("#f4f7fb"), C("#dde8f4"), C("#c9d4e0") };   // white, pale blue, silver
    // Settled snow at map pixel (x, y) for a cover of 0..1: its colour, or 0 where none lies. A pixel turns white once the
    // cover passes its own threshold: tops of objects (the pixel above is not the same object) first, then the ground in
    // patches (low noise + grain), roads later (trodden), the rest of an object only in deep snow; never open water or
    // a window pixel. Two tones, lit and shade. DotMap/Atmosphere repeats this live with its own noise.
    public static bool SnowSettles = false;   // settled snow in the snow shots (off by default, like DotMapAtmosphere.snowSettles)
    static int SnowCover(int x, int y, double cover)
    {
        int j = y * W + x; if (kind[j] == 1 && !stamped[j]) return 0;
        if (px[j] == WindowCol) return 0;
        double n = VNoise(x * 0.12, y * 0.12, 941) * 0.85 + Hash(x, y, 942) * 0.15, need;
        if (stamped[j]) need = (y == 0 || objId[j - W] != objId[j]) ? (TreeTop(j) ? 0.3 : -0.2) : 0.75;   // roofs first, tree crowns later
        else need = kind[j] == 3 || roadEdge[j] ? 0.4 : 0.1;
        if (n * 0.85 + need >= cover) return 0;
        return n > 0.5 || need < 0 ? C("#eef3f8") : C("#d3dce6");
    }
    // 0 nothing, 1 a falling flake, 2 a flake resting where it landed
    static int SnowAt(int x, int y, double t, out int tone)
    {
        tone = 0;
        for (int cx = FloorDiv(x - 1, SnowCW); cx <= FloorDiv(x + 1, SnowCW); cx++)
            for (int cy = FloorDiv(y, SnowCH); cy <= FloorDiv(y + SnowFall, SnowCH); cy++)
            {
                if (Hash(cx, cy, 911) >= 0.3) continue;
                int lx = cx * SnowCW + (int)(Hash(cx, cy, 912) * SnowCW), ly = cy * SnowCH + (int)(Hash(cx, cy, 913) * SnowCH);
                double p = t / 3 + Hash(cx, cy, 914), ph = p - Math.Floor(p);
                int fx, fy, kind2;
                if (ph < 0.8)
                {
                    int sw = ((int)Math.Floor(ph * 6 + Hash(cx, cy, 915) * 4)) & 3;   // sway: 0, +1, 0, -1
                    fx = lx + (sw == 1 ? 1 : sw == 3 ? -1 : 0); fy = ly - (int)Math.Floor((1 - ph / 0.8) * SnowFall); kind2 = 1;
                }
                else
                {
                    bool inMap = lx >= 0 && ly >= 0 && lx < W && ly < H;
                    if (inMap && kind[ly * W + lx] == 1 && !stamped[ly * W + lx]) continue;   // melts on the water
                    fx = lx; fy = ly; kind2 = 2;
                }
                if (fx == x && fy == y) { tone = (int)(Hash(cx, cy, 916) * 3) % 3; return kind2; }
            }
        return 0;
    }
    // Stepped mist, thicker toward the top of the map (farther away): six steps from 0.12 to 0.36. The step edges wander
    // with low noise like fog banks; they used to be four straight rows and the map looked cut across where they met.
    // DotMap/Atmosphere repeats this live (its own noise, drifting with the wind): change both together.
    static double MistAmount(int x, int y)
    {
        double t = (H - y) / (double)H + (Fbm(x * 0.012, y * 0.03, 61, 3) - 0.5) * 0.35;
        int band = Math.Max(0, Math.Min(5, (int)Math.Floor(t * 6)));
        // patches of thick haze (user choice): big soft-edged blobs in two steps, as the Atmosphere shader draws them (it
        // drifts them with the wind)
        double p = Fbm(x * 0.006 + 31.7, y * 0.009 + 5.3, 67, 3);
        double patch = p > 0.6 ? 0.22 : (p > 0.52 ? 0.11 : 0);
        return 0.12 + band * 0.048 + patch;
    }
    static bool TreeTop(int i) { return stamped[i] && treeMask[i]; }
    static bool bldPix(int i) { return stamped[i] && !treeMask[i] && bldCols.Contains(px[i]); }
    internal static double Dist2(int a, int b) { double dr = R(a) - R(b), dg = G(a) - G(b), db = B(a) - B(b); return dr * dr * 0.3 + dg * dg * 0.59 + db * db * 0.11; }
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
        if (n > 0.64) return "vegetation/tree_gold";   // no leafless trees (dead_tree is never used)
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
        var comp = new int[W * H]; int id = 0; var area = new List<int> { 0 }; var hasBld = new List<bool> { false };
        var stack = new Stack<int>();
        for (int i = 0; i < W * H; i++)
        {
            if (!stamped[i] || comp[i] != 0) continue;
            id++; int a = 0; bool bld = false; stack.Push(i); comp[i] = id;
            while (stack.Count > 0)
            {
                int j = stack.Pop(); a++; int jx = j % W, jy = j / W;
                if (!bld && objId[j] > 0 && (objInfos[objId[j] - 1].name.StartsWith("buildings", StringComparison.Ordinal) || objInfos[objId[j] - 1].name.StartsWith("lamps/", StringComparison.Ordinal))) bld = true;   // lamps are outlined like buildings, so a thin post reads on the ground
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = jx + dx, ny = jy + dy; if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                    int n = ny * W + nx; if (stamped[n] && comp[n] == 0) { comp[n] = id; stack.Push(n); }
                }
            }
            area.Add(a); hasBld.Add(bld);
        }
        var src = (int[])px.Clone(); ringMask = new bool[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            int i = y * W + x; if (stamped[i]) continue;
            int[] nb = { x > 0 ? i - 1 : -1, x < W - 1 ? i + 1 : -1, y > 0 ? i - W : -1, y < H - 1 ? i + W : -1 };
            foreach (int n in nb)
            {
                if (n < 0 || !stamped[n] || owner[n] > 0 || bridgePx[n]) continue;   // bridges carry no outline
                // small clumps of ground props (fern, dry grass, shrub) stay unlined; trees and any clump with a building
                // are outlined however small (a lone cottage used to fall under minArea and had no outline)
                if (area[comp[n]] < minArea && !treeMask[n] && !hasBld[comp[n]]) continue;
                // the ring is the object's colour at 42%, but never lighter than the ground under it at 55%: a light wall
                // at 42% is about as bright as a path and vanished into it (houses looked unlined)
                int ring = Mul(src[n], 0.42), under = Mul(src[i], 0.55);
                if (R(ring) * 30 + G(ring) * 59 + B(ring) * 11 > R(under) * 30 + G(under) * 59 + B(under) * 11) ring = under;
                px[i] = Nearest(ring); objId[i] = objId[n]; sunShadow[i] = false; ringMask[i] = true; if (objId[n] == 0 && roadEdge[n]) roadEdge[i] = true; break;   // the ring belongs to the object (or bridge) it outlines; no longer shaded ground (SunlessGround would lift it away at night)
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
        W = nw; H = nh; px = np; kind = nk; wdist = nd; downsampled = true; stamped = new bool[W * H]; owner = new int[W * H]; treeMask = new bool[W * H]; sunShadow = new bool[W * H]; objId = new int[W * H]; roadEdge = new bool[W * H]; bridgePx = new bool[W * H];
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

    // A bridge is the road carried over the water (drawn at native size):
    //   deck   as wide as the bridge, straight across it, in one flat road colour (user choice: simple); a gentle hump
    //          (up to 1.5 px) in the middle. Road pixels (layer export, walkers).
    //   side   the deck's thickness: one 1 px row under it, over the water only, one shade of the road colour, so the
    //          deck stands above the water. No outline (bridgePx, user choice).
    //   reflection  the deck mirrored on the water under it, one flat light water colour like a building's: plain
    //          water pixels (not stamped), so no outline rings it.
    static void DrawBridge(double[] b)
    {
        if (!downsampled) return;
        double ax = (b[0] + OX) / 2.0, ay = (b[1] + OY) / 2.0, bx = (b[2] + OX) / 2.0, by = (b[3] + OY) / 2.0;
        double dx = bx - ax, dy = by - ay, len = Math.Sqrt(dx * dx + dy * dy); if (len < 1e-6) return;
        dx /= len; dy /= len;
        double half = Math.Max(1.25, b[4] / 4.0 - 0.5);   // half the deck width in native px (b[4] is the core width): about the road's width
        int x0 = (int)Math.Floor(Math.Min(ax, bx) - half) - 3, x1 = (int)Math.Floor(Math.Max(ax, bx) + half) + 3;
        int y0 = (int)Math.Floor(Math.Min(ay, by) - half) - 4, y1 = (int)Math.Floor(Math.Max(ay, by) + half) + 7;
        int bw = x1 - x0 + 1, bh = y1 - y0 + 1; var deck = new bool[bw * bh];
        // the deck: fine steps along and across the centre line, raised by the hump
        int ns = (int)(len * 4) + 1, nw = (int)(half * 8) + 1;
        for (int s = 0; s <= ns; s++)
        {
            double t = s / (double)ns, cx = ax + dx * len * t, cy = ay + dy * len * t;
            double lift = Math.Floor(DSin(t * Math.PI) * 1.5 + 0.5);
            for (int k = 0; k <= nw; k++)
            {
                double v = -half + 2 * half * k / nw;
                int xx = (int)Math.Floor(cx - dy * v + 0.5), yy = (int)Math.Floor(cy + dx * v - lift + 0.5);
                if (xx >= x0 && xx <= x1 && yy >= y0 && yy <= y1) deck[(yy - y0) * bw + (xx - x0)] = true;
            }
        }
        Func<int, int, bool> isDeck = (x, y) => x >= x0 && x <= x1 && y >= y0 && y <= y1 && deck[(y - y0) * bw + (x - x0)];
        int side1 = Nearest(Mul(PathC[0], 0.6));
        // the deck takes the colour of the road it carries, so the two meet seamlessly: the most common colour of the open
        // road around the bridge (no shade, no object), first found on a tie
        int roadCol = PathC[1], best = 0; var seen = new Dictionary<int, int>();
        for (int y = y0 - 6; y <= y1 + 6; y++) for (int x = x0 - 6; x <= x1 + 6; x++)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) continue;
            int i = y * W + x; if (kind[i] != 3 || stamped[i] || sunShadow[i]) continue;
            int n; seen.TryGetValue(px[i], out n); seen[px[i]] = ++n;
            if (n > best) { best = n; roadCol = px[i]; }
        }
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) continue;
            int i = y * W + x;
            if (isDeck(x, y) && kind[i] != 1 && objId[i] > 0) continue;   // ground level: a tree or house already drawn stays
            if (isDeck(x, y))
            {
                px[i] = roadCol; stamped[i] = true; roadEdge[i] = true; bridgePx[i] = true;   // one flat road colour
            }
            else if (kind[i] == 1 && isDeck(x, y - 1))
            {
                px[i] = side1; stamped[i] = true; roadEdge[i] = false; bridgePx[i] = true;   // the deck's side face
            }
        }
        // the reflection: a thin deck just above the water shows its mirror image twice its height lower, so the deck's
        // shape 3-4 px down, in one flat light water colour like a building's reflection (plain water pixels, not
        // stamped: no outline), also 1 px to the right so a steep bridge (whose mirror hides under it) still shows one
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) continue;
            int i = y * W + x;
            if (stamped[i] || kind[i] != 1) continue;
            if (isDeck(x, y - 3) || isDeck(x, y - 4) || isDeck(x - 1, y - 3) || isDeck(x - 1, y - 4)) { px[i] = Water[3]; bridgeRefl.Add(i); }   // 1 px right too: shows beside a steep bridge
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











































