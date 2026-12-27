using Frostline.Client;

namespace Frostline.Mine;

/// <summary>
/// 去讀自己的對戰紀錄，把戰績小本子補正確：輸贏和海克斯以那裡寫的為準，沒開霜線時打的也補得回來。
/// 清單只給最近 20 場；小本子記過的不受這個限制，照編號問得到更早的。
/// 分帳號以前記的，也在這裡照編號認出是不是現在這個帳號打的。
/// 登入時讀一次，之後每打完一場讀一次，平常不去問。一進對局就停，打完再繼續。
/// </summary>
public sealed class CatchUp(IOwnHistory history, MyGames games) : IAsyncDisposable
{
    /// <summary>每次去讀之前等幾秒。剛打完的要過一陣子才查得到；自己先離開的，要等其他人打完。</summary>
    internal IReadOnlyList<double> Waits { get; init; } = [1, 4, 5, 10, 20, 30, 60, 60, 120, 120, 300, 300, 600];
    /// <summary>一場一場問十個人的數字時，中間隔多久。</summary>
    internal TimeSpan Gap { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>舊的那幾場連問幾次都沒有，就等下一次再說。</summary>
    const int Enough = 3;

    readonly Lock _gate = new();
    CancellationTokenSource _stop = new();
    Task _work = Task.CompletedTask;
    bool _open, _over;
    long _last;                // 剛打完、還沒讀到的那一場；沒有是 0
    HashSet<long> _lost = [];  // 小本子記過、已經不在清單上、照編號也問不到的。重新連上客戶端之前不再問

    /// <summary>客戶端的狀況有變化。可以一直呼叫，不會卡住。</summary>
    public void Follow(GameSnapshot now)
    {
        lock (_gate)
        {
            if (now is { Phase: GamePhase.Game, GameId: > 0 } && Modes.IsMayhem(now.QueueId)) _last = now.GameId;
            if (now.Phase == GamePhase.Offline) _lost = []; // 下次登入的可能是另一個帳號
            var open = now is { MyPuuid: not null, Phase: not (GamePhase.Offline or GamePhase.Loading or GamePhase.Game) };
            if (open == _open || _over) return;
            _open = open;
            _ = _stop.CancelAsync(); // 不在這裡直接跑等的人後面的程式，現在還拿著鎖
            if (!open) return;
            _stop = new();
            _work = RunAsync(_work, _stop.Token);
        }
    }

    async Task RunAsync(Task before, CancellationToken ct)
    {
        await before.ConfigureAwait(false); // 上一輪已經叫停，等它真的停下來
        try
        {
            for (var tries = 0; tries < Waits.Count; tries++)
            {
                await Task.Delay(TimeSpan.FromSeconds(Waits[tries]), ct).ConfigureAwait(false);
                var (found, all) = await ReadAsync(tries >= Enough, ct).ConfigureAwait(false);
                if (found && (all || tries >= Enough)) return;
            }
            Log.Info("自己的對戰紀錄一直查不到，下次再補");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Warn("讀自己的對戰紀錄時出錯，下次再補", e); }
    }

    /// <returns>問得到，而且剛打完的那一場補好了；其他的也都補好了</returns>
    /// <param name="enough">問夠多次了：還不知道是誰打的，就不再問客戶端，改問使用者</param>
    async Task<(bool Found, bool All)> ReadAsync(bool enough, CancellationToken ct)
    {
        var recent = await history.RecentAsync(ct).ConfigureAwait(false);
        List<OwnMatch> mine = [.. (recent ?? []).Where(m => Modes.IsMayhem(m.Queue) || games.Knows(m.Id))];
        games.Learn(mine);
        long last;
        HashSet<long> lost, missed = [];
        lock (_gate) (last, lost) = (_last, _lost);
        // 剛打完的那一場先問，不等清單上有它
        long[] listed = [.. last > 0 ? [last] : (long[])[], .. mine.OrderByDescending(m => m.At).Select(m => m.Id)];
        // 連清單都問不到，就先不問更早的
        long[] older = recent is null ? [] : [.. games.All.Select(g => g.Id).Except(listed).Except(lost)];
        HashSet<long> unasked = recent is null ? [] : [.. games.Unasked.Except(listed)];
        foreach (var id in games.Lacking([.. listed, .. unasked, .. older]))
        {
            var (match, others) = await history.GetAsync(id, ct).ConfigureAwait(false);
            if (match is not null) games.Learn([match]);
            else if (others && unasked.Contains(id)) games.Deny([id]);
            await Task.Delay(Gap, ct).ConfigureAwait(false); // 剛好開打的話在這裡就停了，不算問不到
            if (match is null && !(others && unasked.Contains(id))) (older.Contains(id) ? lost : missed).Add(id);
        }
        if (enough) games.GiveUp(unasked.Intersect(missed));
        var found = !missed.Contains(last);
        if (found) lock (_gate) if (_last == last) _last = 0;
        return (found && recent is not null, missed.Count == 0);
    }

    public async ValueTask DisposeAsync()
    {
        Task work;
        lock (_gate) { _over = true; _ = _stop.CancelAsync(); work = _work; }
        await work;
    }
}
