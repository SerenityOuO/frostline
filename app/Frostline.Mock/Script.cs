namespace Frostline.Mock;

/// <summary>一場對局從頭到尾的劇本。</summary>
public static class Script
{
    /// <param name="say">每一步開始時呼叫，內容是給人看的說明</param>
    /// <param name="hold">最後一次復活之後，在對局中多停多久（量效能用）</param>
    public static async Task FullAsync(MockServer mock, TimeSpan step, Action<string> say, TimeSpan hold = default, CancellationToken ct = default)
    {
        async Task Phase(string raw, string text) { say($"{text}（{raw}）"); await mock.SetPhaseAsync(raw); await Task.Delay(step, ct); }
        async Task Game(int level, bool dead, double time, string text) { say(text); mock.Game = (level, dead, time); await Task.Delay(step, ct); }

        await Phase("Lobby", "大廳");
        await Phase("Matchmaking", "配對中");
        await Phase("ReadyCheck", "找到對局");
        await Phase("ChampSelect", "選角：選卡片");
        say("選角：倒數，可以換替補席");
        await mock.FinishPicksAsync();
        await Task.Delay(step, ct);
        await Phase("GameStart", "準備載入，名單還是空的");
        await Phase("InProgress", "載入畫面，名單 10 人到齊");
        await Game(3, false, 5, "開打：開場選海克斯");
        await Game(7, false, 300, "升到 7 級，還活著");
        await Game(7, true, 330, "陣亡：第 2 次選海克斯");
        await Game(8, false, 350, "復活");
        await Game(11, true, 600, "11 級陣亡：第 3 次選海克斯");
        await Game(12, false, 620, "復活");
        await Game(15, true, 900, "15 級陣亡：第 4 次選海克斯");
        await Game(16, false, 930, "復活");
        await Task.Delay(hold, ct);
        say("主堡倒下，贏了");
        mock.Result = "Win";
        await Task.Delay(step, ct);
        await Phase("WaitingForStats", "對局結束，等統計");
        await Phase("PreEndOfGame", "結算前");
        await Phase("EndOfGame", "結算畫面");
        await Phase("Lobby", "回到大廳");
    }
}
