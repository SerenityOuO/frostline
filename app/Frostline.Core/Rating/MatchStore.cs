using System.Runtime.InteropServices;
using System.Text;

namespace Frostline.Rating;

/// <summary>某人的一場。X 是選擇分數，還沒有權重表時是 null。</summary>
public readonly record struct SeatRow(long Game, long Start, int Champion, bool Win, double? X);

/// <summary>某人在某一場的原始選擇與戰績。</summary>
public sealed record Picks(int Champion, int Kills, int Deaths, int Assists, int[] Augments, int[] Items, int[] Spells);

public sealed record StoredPlayer(string Puuid, string? Name, string? Tag);

/// <summary>
/// 本機對戰資料庫。常用的（game、seat、player）和少用的原始選擇（picks）分開放，算分時才不用讀進一堆用不到的東西。
/// 名字被隱藏的位置在 game.body 裡存 0，不會進 player 與 seat，所以查不到、列不出來；讀出來時每格給一個不同的負數。
/// </summary>
public sealed class MatchStore : IDisposable
{
    const string Schema = """
        PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA cache_size=-4096; PRAGMA temp_store=MEMORY;
        CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT) WITHOUT ROWID;
        -- games 存了幾場；scored、xs 是有選擇分數的場數與總和；find 是搜尋用的名字；named 是名字取自哪個時間的對局；asked 是上次為了補資料去查的時間
        CREATE TABLE IF NOT EXISTS player(id INTEGER PRIMARY KEY, puuid UNIQUE, games INTEGER, scored INTEGER, xs REAL,
            name TEXT, tag TEXT, find TEXT, named INTEGER DEFAULT 0, asked INTEGER DEFAULT 0);
        -- body：10 個玩家編號（各 4 位元組，藍方在前）＋ 10 個選擇分數（各 1 位元組，× 32）；weights 是哪一張權重表，還沒算是 NULL
        CREATE TABLE IF NOT EXISTS game(id INTEGER PRIMARY KEY, start INTEGER, seconds INTEGER, bluewon INTEGER, weights INTEGER, body BLOB);
        CREATE INDEX IF NOT EXISTS unscored ON game(id) WHERE weights IS NULL;
        CREATE TABLE IF NOT EXISTS picks(game INTEGER PRIMARY KEY, body BLOB);
        CREATE TABLE IF NOT EXISTS seat(player INTEGER, start INTEGER, game INTEGER, champion INTEGER, win INTEGER, x INTEGER,
            PRIMARY KEY(player, start, game)) WITHOUT ROWID;
        """;

    readonly Database db;
    int hidden = -10;   // 隱藏的位置從 −11 往下編；−1～−10 留給目前這場還不知道是誰的格子

    public MatchStore(string file)
    {
        // 開檔那一刻檔案剛好被防毒或備份程式占住時，SQLite 不會等，而是整個連線都變成唯讀。
        // 所以先試寫一個值再還原，寫不進去就重開（BEGIN IMMEDIATE 遇到唯讀不會報錯，測不出來）
        for (int tries = 0; ; tries++)
        {
            db = new(file);
            try { db.Script(Schema); db.Script("BEGIN; PRAGMA user_version=1; ROLLBACK;"); return; }
            catch (DatabaseException e) when (e.ReadOnly && tries < 20) { db.Dispose(); Thread.Sleep(100); }
            catch { db.Dispose(); throw; }
        }
    }
    public void Dispose() => db.Dispose();

    // ───────────── 寫入 ─────────────

    public T Atomically<T>(Func<T> work) => db.Atomically(work);

    /// <summary>存一場；重複的、不能拿來算分的回 false。沒有權重表時先存原始選擇，之後用 ScoreMissing 補算。</summary>
    public bool Add(MatchRecord match, ChoiceWeights? weights)
    {
        var players = match.Players.OrderBy(p => p.Blue ? 0 : 1).ToArray();
        var known = players.Where(p => p.Puuid != "").Select(p => p.Puuid).ToList();
        if (!match.Counts || players.Length != 10 || players.Count(p => p.Blue) != 5 || known.Distinct().Count() != known.Count) return false;
        if (db.Query("SELECT 1 FROM game WHERE id=?1", match.GameId).Any()) return false;

        var game = new GameRecord { Id = match.GameId, Start = match.StartMs, FirstWon = players[0].Win, Table = weights?.Id ?? 0 };
        for (int k = 0; k < 10; k++)
        {
            var p = players[k];
            var x = weights?.Score(p.ChampionId, p.Augments);
            game.X[k] = x ?? 0;
            if (p.Puuid == "") continue;
            var id = db.Query("""
                INSERT INTO player(puuid,games,scored,xs) VALUES(?1,1,?2,?3)
                ON CONFLICT(puuid) DO UPDATE SET games=games+1, scored=scored+?2, xs=xs+?3 RETURNING id
                """, Key(p.Puuid), x is null ? 0 : 1, (x ?? 0) / GameRecord.XScale).Select(r => r.Int(0)).Single();
            // 閒時會補進舊對局，所以只有比目前那個名字更新的才換
            if (!string.IsNullOrEmpty(p.Name))
                db.Run("UPDATE player SET name=?2, tag=?3, find=?4, named=?5 WHERE id=?1 AND named<=?5", id, p.Name, p.Tag, Searchable($"{p.Name}#{p.Tag}"), match.StartMs);
            db.Run("INSERT INTO seat VALUES(?1,?2,?3,?4,?5,?6)", id, match.StartMs, match.GameId, p.ChampionId, p.Win, x is { } v ? (int)v : null);
            game.Players[k] = id;
        }
        db.Run("INSERT INTO game VALUES(?1,?2,?3,?4,?5,?6)", match.GameId, match.StartMs, match.DurationSec, game.FirstWon, weights?.Id, Body(game));
        db.Run("INSERT INTO picks VALUES(?1,?2)", match.GameId, Pack(players));
        return true;
    }

    /// <summary>替還沒有選擇分數的對局補算，一次最多 count 場。回傳補了幾場。</summary>
    public int ScoreMissing(ChoiceWeights weights, int count)
    {
        var missing = db.Query("SELECT id FROM game WHERE weights IS NULL LIMIT ?1", count).Select(r => r.Long(0)).ToList();
        foreach (var id in missing)
        {
            var game = Game(id);
            var picks = PicksOf(id);
            for (int k = 0; k < 10; k++)
            {
                game.X[k] = weights.Score(picks[k].Champion, picks[k].Augments);
                if (game.Players[k] < 0) { game.Players[k] = 0; continue; }
                db.Run("UPDATE player SET scored=scored+1, xs=xs+?2 WHERE id=?1", game.Players[k], game.X[k] / GameRecord.XScale);
                db.Run("UPDATE seat SET x=?4 WHERE player=?1 AND start=?2 AND game=?3", game.Players[k], game.Start, id, (int)game.X[k]);
            }
            db.Run("UPDATE game SET weights=?2, body=?3 WHERE id=?1", id, weights.Id, Body(game));
        }
        return missing.Count;
    }

    /// <summary>用某一張權重表算的分數作廢，等著重算；沒指定是哪一張就全部作廢。</summary>
    public void ForgetScores(int? table = null)
    {
        db.Run("UPDATE game SET weights=NULL WHERE ?1 IS NULL OR weights=?1", table);
        db.Script("UPDATE seat SET x=NULL WHERE game IN (SELECT id FROM game WHERE weights IS NULL);");
        db.Script($"UPDATE player SET (scored,xs)=(SELECT count(x), total(x)/{GameRecord.XScale:F1} FROM seat WHERE player=player.id);");
    }

    /// <summary>清掉對局、玩家與檢驗結論，只留權重表，不可以包在 Atomically 裡。VACUUM 之後檔案才會真的變小，舊名字也不會殘留在檔案裡。</summary>
    public void Wipe()
    {
        db.Script("BEGIN; DELETE FROM seat; DELETE FROM picks; DELETE FROM game; DELETE FROM player; DELETE FROM meta WHERE key<>'weights'; COMMIT;");
        db.Script("VACUUM; PRAGMA wal_checkpoint(TRUNCATE);");
    }

    // ───────────── 讀取 ─────────────

    public string? this[string key]
    {
        get => db.Query("SELECT value FROM meta WHERE key=?1", key).Select(r => r.Text(0)).FirstOrDefault();
        set => db.Run("INSERT OR REPLACE INTO meta VALUES(?1,?2)", key, value);
    }

    public int Players => db.Query("SELECT count(*) FROM player").Select(r => r.Int(0)).Single();
    public int Games => db.Query("SELECT count(*) FROM game").Select(r => r.Int(0)).Single();
    public int Scored => Games - db.Query("SELECT count(*) FROM game WHERE weights IS NULL").Select(r => r.Int(0)).Single();

    /// <summary>沒存過這個人是 0。</summary>
    public int IdOf(string puuid) => db.Query("SELECT id FROM player WHERE puuid=?1", Key(puuid)).Select(r => r.Int(0)).FirstOrDefault();

    public StoredPlayer Player(int id) => db.Query("SELECT puuid,name,tag FROM player WHERE id=?1", id)
        .Select(r => new StoredPlayer(r.IsBlob(0) ? new Guid(r.Blob(0)).ToString() : r.Text(0)!, r.Text(1), r.Text(2))).Single();

    public PlayerTotals Totals(int id) => db.Query("SELECT games,scored,xs FROM player WHERE id=?1", id)
        .Select(r => new PlayerTotals(r.Int(0), r.Int(1), r.Double(2))).FirstOrDefault();

    /// <summary>某人的場次，新到舊。</summary>
    public IEnumerable<SeatRow> Seats(int id, int count = int.MaxValue) =>
        db.Query("SELECT game,start,champion,win,x FROM seat WHERE player=?1 ORDER BY start DESC, game DESC LIMIT ?2", id, count)
            .Select(r => new SeatRow(r.Long(0), r.Long(1), r.Int(2), r.Int(3) != 0, r.IsNull(4) ? null : r.Int(4) / GameRecord.XScale));

    public GameRecord Game(long id) => db.Query("SELECT id,start,bluewon,weights,body FROM game WHERE id=?1", id).Select(Read).Single();

    public int Seconds(long game) => db.Query("SELECT seconds FROM game WHERE id=?1", game).Select(r => r.Int(0)).Single();

    /// <summary>最近幾場有選擇分數的對局，給自我檢驗用。</summary>
    public List<GameRecord> Latest(int count) =>
        db.Query("SELECT id,start,bluewon,weights,body FROM game WHERE weights IS NOT NULL ORDER BY start DESC LIMIT ?1", count).Select(Read).ToList();

    /// <summary>十個位置的原始選擇，順序和 GameRecord.Players 一樣。</summary>
    public Picks[] PicksOf(long game) => Unpack(db.Query("SELECT body FROM picks WHERE game=?1", game).Select(r => r.Blob(0).ToArray()).Single());

    /// <summary>名字裡有這段文字的人；打了 # 才會連標籤一起比。</summary>
    public List<int> Find(string text) => Searchable(text) is not { Length: > 0 } wanted ? []
        : db.Query("SELECT id FROM player WHERE instr(find,?1) BETWEEN 1 AND instr(find,'#')", wanted).Select(r => r.Int(0)).ToList();

    /// <summary>還不知道「我」是誰時的替代：自己的紀錄幾乎一定存得最多。</summary>
    public int Busiest => db.Query("SELECT id FROM player ORDER BY games DESC, id LIMIT 1").Select(r => r.Int(0)).FirstOrDefault();

    /// <summary>這個人存的場次少、最近也沒有為他去查過。</summary>
    public bool NeedsMore(int id, int games, long askedBefore) => db.Query("SELECT 1 FROM player WHERE id=?1 AND games<?2 AND asked<?3", id, games, askedBefore).Any();
    public void MarkAsked(int id, long now) => db.Run("UPDATE player SET asked=?2 WHERE id=?1", id, now);

    // ───────────── 格式 ─────────────

    /// <summary>puuid 是標準格式時只存 16 位元組，其他照原文存。</summary>
    static object Key(string puuid) => Guid.TryParseExact(puuid, "D", out var id) && id.ToString() == puuid ? id.ToByteArray() : puuid;

    /// <summary>全形變半形、不分大小寫、去掉空白。</summary>
    static string Searchable(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    static byte[] Body(GameRecord game) => [.. MemoryMarshal.AsBytes<int>(game.Players), .. MemoryMarshal.AsBytes<sbyte>(game.X)];

    GameRecord Read(Database.Row row)
    {
        var game = new GameRecord { Id = row.Long(0), Start = row.Long(1), FirstWon = row.Int(2) != 0, Table = row.Int(3) };
        var body = row.Blob(4);
        MemoryMarshal.Cast<byte, int>(body[..40]).CopyTo(game.Players);
        MemoryMarshal.Cast<byte, sbyte>(body[40..]).CopyTo(game.X);
        for (int k = 0; k < 10; k++) if (game.Players[k] == 0) game.Players[k] = --hidden;
        return game;
    }

    static byte[] Pack(MatchPlayer[] players)
    {
        var bytes = new MemoryStream(400);
        using var writer = new BinaryWriter(bytes);
        foreach (var p in players)
        {
            foreach (var v in (int[])[p.ChampionId, p.Kills, p.Deaths, p.Assists]) writer.Write7BitEncodedInt(v);
            foreach (var list in (IEnumerable<int>[])[p.Augments, p.Items, p.Spells])
            {
                var used = list.Where(v => v != 0).ToArray();   // 0 是空格子
                writer.Write7BitEncodedInt(used.Length);
                foreach (var v in used) writer.Write7BitEncodedInt(v);
            }
        }
        return bytes.ToArray();
    }

    static Picks[] Unpack(byte[] body)
    {
        var reader = new BinaryReader(new MemoryStream(body));
        int Number() => reader.Read7BitEncodedInt();
        int[] List() { var list = new int[Number()]; for (int i = 0; i < list.Length; i++) list[i] = Number(); return list; }
        var players = new Picks[10];
        for (int k = 0; k < 10; k++) players[k] = new(Number(), Number(), Number(), Number(), List(), List(), List());
        return players;
    }
}
