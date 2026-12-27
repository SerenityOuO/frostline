using System.Text.Json;
using Frostline.Configuration;

namespace Frostline.Stats;

/// <summary>大家玩一位英雄時，一場平均打成怎樣。拿來和自己的戰績比。</summary>
/// <param name="Of">哪一版的</param>
/// <param name="Games">從幾場算出來的</param>
/// <param name="Length">一場幾秒</param>
/// <param name="Share">傷害占整隊幾成</param>
/// <param name="Join">參團率</param>
/// <param name="Held">控場幾秒</param>
public sealed record Norm(string Of, long Games, double Length, double Share, double Join, double Deaths, double Taken, double Held, double Towers);

/// <summary>
/// 大家的平均（ARAMKit，全部玩家）。只拿自己玩過的英雄，一位一版只拿一次：來源一位的檔就有 400 KB，而且每天都換新的路徑，
/// 跟著換的話每天都要重抓一輪。要的只有這幾個數字，幾百萬場的平均隔幾天也不會變。
/// </summary>
/// <param name="file">存在哪裡。刪掉也沒關係，會重新拿</param>
/// <param name="json">拿 ARAMKit 的檔案，見 <see cref="IStatsSource.GetJsonAsync"/></param>
/// <param name="paused">現在不可以連線（對局中）</param>
public sealed class Norms(string file, Func<string, Task<byte[]?>> json, Func<bool> paused)
{
    /// <summary>不到這麼多場的平均不拿來比（使用者定的），剛改版的頭幾天先用上一版的。</summary>
    const int Enough = 10_000;
    static readonly TimeSpan Rest = TimeSpan.FromMinutes(1);

    readonly Lock _gate = new(), _disk = new();
    readonly Dictionary<int, Norm> _known = Load(file);
    readonly Dictionary<int, string> _none = []; // 問過、沒有能用的：記的是哪一份資料，換了新的一份才再問
    IReadOnlyList<int> _wanted = [];
    bool _busy;
    DateTime _restUntil; // 剛剛連不上，過了這個時間才再問

    /// <summary>又拿到一位，或不再等了。在背景執行緒觸發。</summary>
    public event Action? Changed;

    /// <summary>手上有的馬上給；還沒有的、上一版的在背景拿，照給的順序。</summary>
    /// <returns>Busy：還缺幾位，正在拿</returns>
    public (IReadOnlyDictionary<int, Norm> Known, bool Busy) Look(IReadOnlyList<int> champions)
    {
        lock (_gate)
        {
            _wanted = champions;
            if (!_busy && champions.Count > 0 && !paused() && DateTime.UtcNow >= _restUntil)
            {
                _busy = true;
                _ = Task.Run(FillAsync);
            }
            return (champions.Where(_known.ContainsKey).ToDictionary(id => id, id => _known[id]), _busy && Lacking());
        }
    }

    /// <summary>在 _gate 裡呼叫。</summary>
    bool Lacking() => _wanted.Any(id => !_known.ContainsKey(id) && !_none.ContainsKey(id));

    async Task FillAsync()
    {
        var got = false;
        try
        {
            if (await NewestAsync() is var (version, path))
                while (Next(version, path) is { } id)
                {
                    var file = await json($"{path}/stats/all/champion-details/{id}.json");
                    if (file is null && paused()) break; // 開始打了，不連線。打完再看就會接著拿
                    var norm = file is null ? null : Read(file, version);
                    lock (_gate)
                    {
                        if (norm is null) _none[id] = path;
                        else _known[id] = norm;
                    }
                    got |= norm is not null;
                    Changed?.Invoke();
                }
        }
        catch (Exception e) { Log.Warn("大家的平均沒拿齊，先用手上的", e); }

        bool cut;
        lock (_gate)
        {
            cut = _busy && Lacking(); // 全部拿完的話，Next 已經把 _busy 放下了
            if (_busy && !paused()) _restUntil = DateTime.UtcNow + Rest;
            _busy = false;
        }
        if (got) Save();
        if (cut) Changed?.Invoke(); // 沒拿齊就停了，等著的人才知道不用再等
    }

    /// <summary>下一個要拿的。沒有了就在同一個鎖裡收工，這之後才要的會另外開始，不會漏掉。</summary>
    int? Next(string version, string path)
    {
        lock (_gate)
        {
            foreach (var id in _wanted)
                if (_known.GetValueOrDefault(id)?.Of != version && _none.GetValueOrDefault(id) != path) return id;
            _busy = false;
            return null;
        }
    }

    /// <summary>清單裡的第一個就是最新的。使用者挑舊版本來看時，自己的戰績還是和最新的比。</summary>
    async Task<(string Version, string Path)?> NewestAsync()
    {
        if (await json("data/versions.json") is not { } list) return null;
        using var doc = JsonDocument.Parse(list);
        foreach (var one in doc.RootElement.GetProperty("versions").EnumerateArray())
            if (one.GetProperty("version").GetString() is { Length: > 0 } version && one.GetProperty("dataPath").GetString() is { Length: > 0 } path) return (version, path);
        return null;
    }

    /// <summary>場數太少、或來源改了格式讀不懂的是 null。</summary>
    static Norm? Read(byte[] file, string version)
    {
        try
        {
            using var doc = JsonDocument.Parse(file);
            var one = doc.RootElement.GetProperty("champion").GetProperty("stats");
            var (games, length) = (Of("sampleCount"), Of("gameDuration"));
            return games < Enough || length <= 0 ? null
                : new(version, (long)games, length, Of("damageShare"), Of("killParticipation"), Of("deaths"), Of("damageTaken"), Of("timeCcingOthers"), Of("damageDealtToTurrets"));
            double Of(string name) => one.GetProperty(name).GetDouble();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    static Dictionary<int, Norm> Load(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<int, Norm>>(File.ReadAllBytes(file), Json.Options) ?? [] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; } // 重新拿就有
    }

    void Save()
    {
        lock (_disk)
            try
            {
                byte[] all;
                lock (_gate) all = JsonSerializer.SerializeToUtf8Bytes(_known, Json.Options);
                File.WriteAllBytes(file + ".tmp", all);
                Swap.File(file + ".tmp", file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("大家的平均存不下來，下次再拿", e); }
    }
}
