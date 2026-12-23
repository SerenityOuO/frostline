namespace Frostline.App.Overlay;

/// <summary>隱藏分浮窗什麼時候打開：載入畫面自動出現，進場 6 秒後自動收起，Alt+` 隨時切換。</summary>
public sealed class RatingsGate
{
    public static readonly TimeSpan StayAfterStart = TimeSpan.FromSeconds(6);
    GamePhase phase;
    bool countdown;

    public bool Open { get; private set; }
    /// <summary>只有這段時間才占用快速鍵，平常讓給別的程式。</summary>
    public bool Usable => phase is GamePhase.Loading or GamePhase.Game;

    /// <summary>階段變了就呼叫。回傳 true 代表要開始倒數，時間到再呼叫 <see cref="TimeUp"/>。</summary>
    public bool Enter(GamePhase next)
    {
        if (next == phase) return false;
        var before = phase;
        phase = next;
        if (next == GamePhase.Loading) Open = true;
        else if (next != GamePhase.Game || before != GamePhase.Loading) Open = false; // 打到一半才開霜線時也不自己跳出來
        return countdown = Open && next == GamePhase.Game;
    }

    public void TimeUp()
    {
        if (countdown) Open = countdown = false;
    }

    public void Toggle()
    {
        if (!Usable) return;
        Open = !Open;
        countdown = false; // 使用者自己按過，就不再自動收
    }
}
