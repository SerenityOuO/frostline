namespace Frostline.Client;

/// <summary>
/// 看到的這一身裝備是不是自己的。維爾戈附身時，遊戲說他身上是對方的裝備，最久 10 秒就換回來（LoL Wiki 的 Viego，2026-12-25 版）。
/// 不擋的話每附身一次，推薦就跟著對方換過去、再換回來。
/// </summary>
sealed class Possession
{
    const int Viego = 234;
    const double Longest = 12;   // 秒。附身最久 10 秒，多留一點

    (IReadOnlyList<int> Worn, double Since)? _maybe;   // 剛換上、還不確定是不是自己的

    /// <summary>陣亡時不會在附身，馬上就算；活著時同一身要撐得比附身久才算。別的英雄一律馬上算。</summary>
    /// <param name="known">上一次確定是自己的那一身</param>
    /// <param name="time">對局進行了幾秒</param>
    public bool Mine(int champion, IReadOnlyList<int> worn, IReadOnlyList<int> known, bool dead, double time)
    {
        if (champion != Viego || dead || worn.SequenceEqual(known)) { _maybe = null; return true; }
        if (_maybe is { } maybe && maybe.Worn.SequenceEqual(worn)) return time - maybe.Since >= Longest;
        _maybe = (worn, time);
        return false;
    }
}
