// 霜線「推估隱藏分」C# 移植版。演算法與 ../frostline_rating.py 逐步對應，沒有外部套件。
// 改這裡時請同步改 Python 版，並用 tests/fixtures/rating/*.json 核對。
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Frostline.Rating;

public sealed class RatingConfig
{
    public double StyleGain = 0.215, StyleNoise = 0.61, StylePersonal = 0.072, GameNoise = 0.036, XCenter = 0.0;
    public double LobbyCorr2 = 0.60, LeafCorr2 = 0.50, FriendCorr = 0.35, WinBeta = 0.9;
    public int PartyMinSame = 2, MaxHist = 50, MinOwnGames = 5;
    public double PartyMinRatio = 0.8, DriftVar = 0.04;
    public double ScaleMean = 1500, ScaleSd = 250, SdLow = 0.80, SdMid = 0.55, SdHigh = 0.42;
    /// <summary>畫面上的誤差再放寬多少（公式只算抽樣誤差，沒算「參數猜錯」）；通過自我檢驗後也不要拿掉。</summary>
    public double MarginScale = 1.25;

    /// <summary>權重只有「英雄排行＋海克斯排行」4 個檔案時用這組（16.24 的數字；換版本要照 build_weights.rankings_config 重算）。</summary>
    public static RatingConfig RankingsOnly() => new() { StyleGain = 0.0626, StyleNoise = 0.1771, StylePersonal = 0.0208, GameNoise = 0.0104 };
}

/// <summary>一場對局，固定 64 位元組；直接整塊讀寫 games.bin。前 5 人同隊、後 5 人同隊。</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1, Size = 64)]
public unsafe struct GameRecord
{
    public long GameId;
    public int StartMinute;          // 1970 起的分鐘數
    public byte Flags;               // bit0：前 5 人那隊獲勝；bit1：有選擇分數
    public byte WeightTable;         // 算 x 時用的權重表編號
    public fixed int Player[10];     // 玩家編號（players.bin 的第幾筆）
    public fixed sbyte X[10];        // 選擇分數 × 32
    public const double XScale = 32.0;
}

public enum Sufficiency { None, Low, Mid, High }

public readonly record struct PlayerRating(int Player, double Z, double Sd, int OwnGames, int Party, Sufficiency Level, int? Score, int? Margin80);
public sealed record LobbyRating(PlayerRating[] Players, double LobbyZ, double LobbySd, List<int[]> Parties);

/// <summary>記憶體內的對局庫。每位玩家一條「由新加入到舊」的鏈，加入一場只要改 10 個指標，不用重建索引。</summary>
public sealed unsafe class GameStore
{
    GameRecord[] _g; int[] _next; int _n;
    int[] _head; int[] _cnt; int[] _xn; float[] _xs;
    readonly HashSet<long> _ids;

    public GameStore(int games = 1024, int players = 8192)
    {
        _g = new GameRecord[games]; _next = new int[games * 10]; _head = new int[players]; Array.Fill(_head, -1);
        _cnt = new int[players]; _xn = new int[players]; _xs = new float[players]; _ids = new HashSet<long>(games);
    }
    public int Count => _n;
    public ref readonly GameRecord this[int i] => ref _g[i];

    /// <summary>加入一場；重複的對局、或有人身分不明（負數編號）的對局回傳 false，不收。</summary>
    public bool Add(in GameRecord r)
    {
        for (int k = 0; k < 10; k++) if (r.Player[k] < 0) return false;
        if (!_ids.Add(r.GameId)) return false;
        if (_n == _g.Length) { Array.Resize(ref _g, _n * 3 / 2 + 16); Array.Resize(ref _next, _g.Length * 10); }
        _g[_n] = r;
        for (int k = 0; k < 10; k++)
        {
            int p = r.Player[k];
            if (p >= _head.Length)
            {
                int old = _head.Length, m = Math.Max(p + 1, old * 3 / 2);
                Array.Resize(ref _head, m); Array.Fill(_head, -1, old, m - old);
                Array.Resize(ref _cnt, m); Array.Resize(ref _xn, m); Array.Resize(ref _xs, m);
            }
            _next[_n * 10 + k] = _head[p]; _head[p] = _n * 10 + k; _cnt[p]++;
            if ((r.Flags & 2) != 0) { _xn[p]++; _xs[p] += (float)(r.X[k] / GameRecord.XScale); }
        }
        _n++;
        return true;
    }
    /// <summary>負數編號代表「已隱藏或還不知道是誰」，一律當成沒有資料。</summary>
    public int OwnGames(int p) => p >= 0 && p < _cnt.Length ? _cnt[p] : 0;
    public (int n, double sum) Style(int p) => p >= 0 && p < _xn.Length ? (_xn[p], _xs[p]) : (0, 0);

    /// <summary>某人最近 max 場的索引（依開始時間排序，和加入順序無關）。</summary>
    public List<int> Recent(int p, int max)
    {
        var l = new List<int>();
        if (p >= 0 && p < _head.Length) for (int e = _head[p]; e >= 0; e = _next[e]) l.Add(e / 10);
        l.Sort((a, b) => _g[a].StartMinute != _g[b].StartMinute ? _g[a].StartMinute.CompareTo(_g[b].StartMinute) : _g[a].GameId.CompareTo(_g[b].GameId));
        return l.Count > max ? l.GetRange(l.Count - max, max) : l;
    }
}

public static unsafe class RatingEngine
{
    public static (double j, double h) Through(double prec, double info, double c2, double c)
    {
        double s = 1.0 / (1.0 + prec), d = c2 * s + 1.0 - c2;
        return (1.0 / d - 1.0, c * info * s / d);
    }
    public static (double j, double h) StyleEvidence(int n, double total, RatingConfig f)
    {
        if (n <= 0 || f.StyleGain <= 0) return (0, 0);
        double a = f.StyleGain, v = f.StylePersonal + f.StyleNoise / n;
        return (a * a / v, a * (total / n - f.XCenter) / v);
    }
    public static double PartyCorr2(int k, RatingConfig f) => (1.0 + (k - 1) * f.FriendCorr) / k;
    static double UnitWeight(int k, RatingConfig f) => 1.0 / (k * Math.Sqrt(PartyCorr2(k, f)));
    static ulong Key(int a, int b) => a < b ? ((ulong)(uint)a << 32) | (uint)b : ((ulong)(uint)b << 32) | (uint)a;

    /// <summary>把 10 人分成小隊；unit[k] = 該位置所屬小隊在本場的代表位置。</summary>
    public static void Parties(ReadOnlySpan<int> pl, Dictionary<ulong, (int s, int o)> pairs, RatingConfig f, int includeSelf, Span<int> unit)
    {
        int need = f.PartyMinSame + includeSelf;
        for (int k = 0; k < 10; k++) unit[k] = k;
        for (int b = 0; b < 10; b += 5)
            for (int i = b; i < b + 5; i++)
                for (int j = i + 1; j < b + 5; j++)
                {
                    if (!pairs.TryGetValue(Key(pl[i], pl[j]), out var c) || c.s < need || c.s < f.PartyMinRatio * (c.s + c.o)) continue;
                    int x = unit[i], y = unit[j];
                    if (x == y) continue;
                    int lo = Math.Min(x, y), hi = Math.Max(x, y);
                    for (int k = b; k < b + 5; k++) if (unit[k] == hi) unit[k] = lo;
                }
    }

    public static LobbyRating Rate(ReadOnlySpan<int> lobby, GameStore store, RatingConfig f)
    {
        double r2 = f.LobbyCorr2, l2 = f.LeafCorr2, r = Math.Sqrt(r2), l = Math.Sqrt(l2), bw = f.WinBeta / 5.0;
        double a2 = f.StyleGain * f.StyleGain, gn = a2 > 0 ? f.GameNoise / (a2 * l2) : 0;

        // 1) 10 人各自最近 N 場的聯集，以及成對的同隊／對戰場數
        var histSet = new HashSet<int>();
        foreach (int p in lobby) foreach (int g in store.Recent(p, f.MaxHist)) histSet.Add(g);
        var hist = new List<int>(histSet);
        hist.Sort((a, b) => store[a].StartMinute != store[b].StartMinute ? store[a].StartMinute.CompareTo(store[b].StartMinute) : store[a].GameId.CompareTo(store[b].GameId));
        var seen = new Dictionary<int, int>(hist.Count * 9);
        foreach (int gi in hist) { ref readonly var g = ref store[gi]; for (int k = 0; k < 10; k++) { CollectionsMarshal.GetValueRefOrAddDefault(seen, g.Player[k], out _)++; } }
        foreach (int p in lobby) CollectionsMarshal.GetValueRefOrAddDefault(seen, p, out _) += 2;
        var pairs = new Dictionary<ulong, (int s, int o)>();
        Span<int> pos = stackalloc int[10];
        foreach (int gi in hist)
        {
            ref readonly var g = ref store[gi]; int m = 0;
            for (int k = 0; k < 10; k++) if (seen[g.Player[k]] >= 2) pos[m++] = k;
            for (int i = 0; i < m; i++) for (int j = i + 1; j < m; j++)
                {
                    ref var c = ref CollectionsMarshal.GetValueRefOrAddDefault(pairs, Key(g.Player[pos[i]], g.Player[pos[j]]), out _);
                    if (pos[i] < 5 == pos[j] < 5) c.s++; else c.o++;
                }
        }

        // 2) 每場其他人的證據 → 這場的水準 → 這 10 人（或他們的小隊）
        var core = new Dictionary<int, int>(64); var who = new List<int>(64);
        int Core(int p) { if (!core.TryGetValue(p, out int i)) { i = who.Count; core[p] = i; who.Add(p); } return i; }
        foreach (int p in lobby) Core(p);
        var obs = new List<(int start, int len, double w, double j, double h)>(hist.Count * 3);
        var mem = new List<int>(hist.Count * 6);
        var links = new List<(int start, int len)>();
        Span<int> unit = stackalloc int[10]; Span<int> pl = stackalloc int[10]; Span<double> mj = stackalloc double[10], mh = stackalloc double[10];
        foreach (int gi in hist)
        {
            ref readonly var g = ref store[gi];
            for (int k = 0; k < 10; k++) pl[k] = g.Player[k];
            Parties(pl, pairs, f, 1, unit);
            double aj = 0, ah = 0;
            for (int k = 0; k < 10; k++)
            {
                var (n0, s0) = store.Style(pl[k]); var e = StyleEvidence(n0, s0, f);
                (mj[k], mh[k]) = Through(e.j, e.h, l2, l); aj += mj[k]; ah += mh[k];
            }
            bool win0 = (g.Flags & 1) != 0;
            for (int u = 0; u < 10; u++)
            {
                if (unit[u] != u) continue;
                bool has = false; int len = 0; double j = aj, h = ah;
                for (int k = u; k < 10; k++) if (unit[k] == u) { len++; j -= mj[k]; h -= mh[k]; if (lobby.IndexOf(pl[k]) >= 0) has = true; }
                if (!has) continue;
                int st = mem.Count;
                for (int k = u; k < 10; k++) if (unit[k] == u) mem.Add(Core(pl[k]));
                double oj = Math.Max(j, 0), q = 1.0 / (1.0 + oj * gn), oh = h * q; oj *= q;
                var (pj, ph) = Through(oj, oh, r2, r);
                if (len > 1) links.Add((st, len));
                obs.Add((st, len, UnitWeight(len, f), pj, ph));
                if (bw > 0)
                {
                    bool won = win0 == u < 5; double e = l * oh / (1.0 + oj);
                    obs.Add((st, len, 1.0, 0.25 * bw * bw, bw * ((won ? 1.0 : 0.0) - 0.5) + 0.25 * bw * bw * len * e));
                }
            }
        }

        // 3) 核心玩家的聯合高斯
        Parties(lobby, pairs, f, 0, unit);
        var nowUnits = new List<(int start, int len, int[] players)>();
        for (int u = 0; u < 10; u++)
        {
            if (unit[u] != u) continue;
            int st = mem.Count; var ps = new List<int>();
            for (int k = u; k < 10; k++) if (unit[k] == u) { mem.Add(Core(lobby[k])); ps.Add(lobby[k]); }
            ps.Sort(); nowUnits.Add((st, ps.Count, ps.ToArray())); if (ps.Count > 1) links.Add((st, ps.Count));
        }
        int n = who.Count; var comp = new int[n]; for (int i = 0; i < n; i++) comp[i] = i;
        int Find(int i) { while (comp[i] != i) i = comp[i]; return i; }
        foreach (var (st, len) in links) for (int k = 1; k < len; k++) { int a = Find(mem[st]), b = Find(mem[st + k]); if (a != b) comp[Math.Max(a, b)] = Math.Min(a, b); }
        var root = new int[n]; var size = new int[n]; for (int i = 0; i < n; i++) { root[i] = Find(i); size[root[i]]++; }
        var A = new double[n * n]; var y = new double[n]; double fc = f.FriendCorr;
        for (int i = 0; i < n; i++)
        {
            int k = size[root[i]];
            if (k == 1) A[i * n + i] += 1; else
            {
                double o = -fc / ((1 - fc) * (1 + (k - 1) * fc)); A[i * n + i] += 1 / (1 - fc);
                for (int j = 0; j < n; j++) if (root[j] == root[i]) A[i * n + j] += o;
            }
            var (n0, s0) = store.Style(who[i]); var e = StyleEvidence(n0, s0, f); A[i * n + i] += e.j; y[i] += e.h;
        }
        void AddObs(int st, int len, double w, double j, double h)
        {
            for (int a = 0; a < len; a++) { int ia = mem[st + a]; for (int b = 0; b < len; b++) A[ia * n + mem[st + b]] += j * w * w; y[ia] += h * w; }
        }
        foreach (var o in obs) AddObs(o.start, o.len, o.w, o.j, o.h);
        var S = CholeskyInverse(A, n); var mu = Mul(S, y, n);

        // 4) 現在這場互相參照
        var ups = new (double w, double j, double h)[nowUnits.Count]; double sj = 0, sh = 0;
        for (int u = 0; u < ups.Length; u++)
        {
            var (st, len, _) = nowUnits[u]; double w = UnitWeight(len, f), mean = 0, var = 0;
            for (int a = 0; a < len; a++) { mean += mu[mem[st + a]]; for (int b = 0; b < len; b++) var += S[mem[st + a] * n + mem[st + b]]; }
            mean *= w; var *= w * w;
            var (j, h) = Through(Math.Max(1 / var - 1, 0), mean / var, r2, r); ups[u] = (w, j, h); sj += j; sh += h;
        }
        for (int u = 0; u < ups.Length; u++)
        {
            var (a, b) = Through(Math.Max(sj - ups[u].j, 0), sh - ups[u].h, r2, r);
            AddObs(nowUnits[u].start, nowUnits[u].len, ups[u].w, a, b);
        }
        S = CholeskyInverse(A, n); mu = Mul(S, y, n);
        var parties = new List<int[]>(); foreach (var u in nowUnits) if (u.len > 1) parties.Add(u.players);
        var res = new PlayerRating[10];
        for (int k = 0; k < 10; k++)
        {
            int p = lobby[k], i = core[p]; double z = mu[i], sd = Math.Sqrt(S[i * n + i] + f.DriftVar); int own = store.OwnGames(p);
            var lv = own < f.MinOwnGames || sd > f.SdLow ? Sufficiency.None : sd <= f.SdHigh ? Sufficiency.High : sd <= f.SdMid ? Sufficiency.Mid : Sufficiency.Low;
            int party = parties.FindIndex(q => Array.IndexOf(q, p) >= 0) + 1; bool ok = lv != Sufficiency.None;
            res[k] = new(p, z, sd, own, party, lv, ok ? (int)Math.Round(f.ScaleMean + f.ScaleSd * z) : null, ok ? (int)Math.Round(1.2816 * f.ScaleSd * sd * f.MarginScale) : null);
        }
        double v = 1 / (1 + sj);
        return new(res, sh * v * r, Math.Sqrt(r2 * v), parties);
    }

    static double[] Mul(double[] S, double[] y, int n)
    {
        var m = new double[n]; for (int i = 0; i < n; i++) { double t = 0; for (int k = 0; k < n; k++) t += S[i * n + k] * y[k]; m[i] = t; }
        return m;
    }
    public static double[] CholeskyInverse(double[] A, int n)
    {
        var L = new double[n * n];
        for (int i = 0; i < n; i++) for (int j = 0; j <= i; j++)
            {
                double t = A[i * n + j]; for (int k = 0; k < j; k++) t -= L[i * n + k] * L[j * n + k];
                L[i * n + j] = i == j ? Math.Sqrt(Math.Max(t, 1e-12)) : t / L[j * n + j];
            }
        var X = new double[n * n]; var y = new double[n];
        for (int c = 0; c < n; c++)
        {
            Array.Clear(y);
            for (int i = c; i < n; i++) { double t = i == c ? 1 : 0; for (int k = c; k < i; k++) t -= L[i * n + k] * y[k]; y[i] = t / L[i * n + i]; }
            for (int i = n - 1; i >= 0; i--) { double t = y[i]; for (int k = i + 1; k < n; k++) t -= L[k * n + i] * X[k * n + c]; X[i * n + c] = t / L[i * n + i]; }
        }
        return X;
    }
}
