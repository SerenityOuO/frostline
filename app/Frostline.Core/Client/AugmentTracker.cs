namespace Frostline.Client;

/// <summary>
/// 推算現在是不是該選海克斯。遊戲不會告訴我們，只能從等級推：開場、7、11、15 級各一次，
/// 開場那次在泉水選，之後要等陣亡才能選。有些海克斯會多送一次，等級看不出來，所以沒有待選時也要看。
/// </summary>
public sealed class AugmentTracker
{
    /// <summary>開場這段時間內當作還在選第一次；過了就當作選完，免得漏看一次之後整場都對錯次數。</summary>
    const double OpeningSeconds = 120;
    /// <summary>復活時面板可能還開著，選到一半的人會繼續選。</summary>
    const double AfterReviveSeconds = 20;

    int _picked, _level;
    bool _started, _dead, _counted;   // _counted：上一次 MarkPicked 真的有加
    double _time, _lookUntil = OpeningSeconds;

    int Unlocked => _level < 1 ? 0 : _level < 7 ? 1 : _level < 11 ? 2 : _level < 15 ? 3 : 4;

    /// <summary>還有幾次沒選。</summary>
    public int Pending => Math.Max(0, Unlocked - _picked);

    public AugmentMoment Moment => new(Math.Min(_picked + 1, 4), _level, Pending > 0, _started && (_dead || _time < _lookUntil));

    /// <param name="time">對局進行了幾秒</param>
    public void Observe(int level, bool dead, double time)
    {
        if (_dead && !dead) _lookUntil = Math.Max(_lookUntil, time + AfterReviveSeconds);
        (_level, _dead, _time) = (Math.Max(_level, level), dead, time);
        // 中途才啟動：之前的選擇看不到，當作都選完了
        if (!_started && time >= OpeningSeconds) _picked = Unlocked;
        _started = true;
        if (_picked == 0 && time >= OpeningSeconds) _picked = 1;
    }

    public void MarkPicked()
    {
        _counted = Pending > 0;
        if (_counted) _picked++;
    }

    /// <summary>剛才那次其實還沒選（只是把面板收起來）。只能收回最近一次。</summary>
    public void UndoPicked()
    {
        if (_counted) _picked--;
        _counted = false;
    }
}
