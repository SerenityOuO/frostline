using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace Frostline.Clips.Tests;

/// <summary>假的對局資料介面：格式照遊戲的，內容由測試決定。</summary>
sealed class FakeGame : IDisposable
{
    /// <summary>me＝測試玩家自己。遊戲在事件裡只寫名字，不寫 #TW2。</summary>
    public const string Me = "測試玩家";

    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly X509Certificate2 certificate = SelfSigned();
    readonly List<JsonObject> events = [];

    /// <summary>現在是遊戲的第幾秒。</summary>
    public Func<double> Time { get; set; } = () => 0;
    public Func<double, double> Health { get; set; } = _ => 1;
    /// <summary>還有幾秒復活，0＝活著。死了之後 Health 不一定是 0，真的遊戲也是這樣。</summary>
    public Func<double, double> Down { get; set; } = _ => 0;
    /// <summary>觀戰或看重播時，遊戲不會說「你是誰」。</summary>
    public bool Watching { get; set; }
    public bool Closed { get; set; }
    public string Mode { get; set; } = "KIWI";
    public List<string> Requests { get; } = [];

    public Uri Address => new($"https://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");

    public FakeGame()
    {
        listener.Start();
        _ = Task.Run(async () =>
        {
            try { while (true) _ = AnswerAsync(await listener.AcceptTcpClientAsync()); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        });
    }

    void Add(double time, string name, params (string Key, JsonNode? Value)[] more)
    {
        var item = new JsonObject { ["EventID"] = 0, ["EventName"] = name, ["EventTime"] = time };
        foreach (var (key, value) in more) item[key] = value;
        lock (events)
        {
            events.Add(item);
            events.Sort((a, b) => a["EventTime"]!.GetValue<double>().CompareTo(b["EventTime"]!.GetValue<double>()));
            for (var i = 0; i < events.Count; i++) events[i]["EventID"] = i;
        }
    }

    public void Kill(double time, string killer, string victim, params string[] helpers) =>
        Add(time, "ChampionKill", ("KillerName", killer), ("VictimName", victim), ("Assisters", new JsonArray([.. helpers.Select(h => (JsonNode)h)])));
    /// <summary>遊戲自己說這是第幾連殺。</summary>
    public void Multikill(double time, string killer, int streak) => Add(time, "Multikill", ("KillerName", killer), ("KillStreak", streak));
    public void Ace(double time, string team) => Add(time, "Ace", ("Acer", Me), ("AcingTeam", team));
    /// <summary>換下一場。</summary>
    public void Reset() { lock (events) events.Clear(); }
    public void End(double time) => Add(time, "GameEnd", ("Result", "Win"));

    string? Reply(string path)
    {
        var now = Time();
        if (Closed || now < 0) return null;
        string Player(string name, string champion, string alias, string team)
        {
            var down = name == Me ? Down(now) : 0;
            return $$"""{"championName":"{{champion}}","rawChampionName":"game_character_displayname_{{alias}}","riotId":"{{name}}#TW2","riotIdGameName":"{{name}}","summonerName":"{{name}}","team":"{{team}}","isDead":{{(down > 0 ? "true" : "false")}},"respawnTimer":{{down.ToString("0.000", CultureInfo.InvariantCulture)}},"level":9}""";
        }
        lock (events) return path.Split('?')[0]["/liveclientdata/".Length..] switch
        {
            "playerlist" => $"[{Player("隊友", "拉克絲", "Lux", "ORDER")},{Player(Me, "雷茲", "Ryze", "ORDER")},{Player("敵人甲", "凱爾", "Kayle", "CHAOS")},{Player("敵人乙", "蓋倫", "Garen_Name", "CHAOS")}]",
            "gamestats" => $$"""{"gameMode":"{{Mode}}","gameTime":{{now:0.000}},"mapName":"Map12","mapNumber":12,"mapTerrain":"Default"}""",
            "activeplayer" when Watching => """{"error":"Spectator mode doesn't currently support this feature"}""",
            "activeplayer" => $$"""{"riotId":"{{Me}}#TW2","championStats":{"currentHealth":{{Health(now) * 2000:0.0}},"maxHealth":2000.0},"level":9}""",
            "eventdata" => new JsonObject { ["Events"] = new JsonArray([.. events.Where(e => e["EventTime"]!.GetValue<double>() <= now && e["EventID"]!.GetValue<int>() >= int.Parse(path.Split("eventID=")[^1])).Select(e => e.DeepClone())]) }.ToJsonString(),
            _ => null,
        };
    }

    async Task AnswerAsync(TcpClient connection)
    {
        try
        {
            using var _ = connection;
            await using var stream = new SslStream(connection.GetStream());
            await stream.AuthenticateAsServerAsync(certificate);
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            while (await reader.ReadLineAsync() is { Length: > 0 } first)
            {
                while (await reader.ReadLineAsync() is { Length: > 0 }) { }
                lock (Requests) Requests.Add(first);
                var body = Reply(first.Split(' ')[1]);
                var bytes = Encoding.UTF8.GetBytes(body ?? "{}");
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(body is null ? 404 : 200)} X\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\n\r\n"));
                await stream.WriteAsync(bytes);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
    }

    static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        using var made = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    public void Dispose()
    {
        listener.Stop();
        certificate.Dispose();
    }
}
