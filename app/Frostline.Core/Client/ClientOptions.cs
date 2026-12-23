using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Frostline.Tests")]

namespace Frostline.Client;

/// <summary>連到哪裡。全部 null 就是真的客戶端；模擬模式只准連本機。</summary>
public sealed record ClientOptions(Uri? LcuBase = null, string? LcuPassword = null, Uri? SgpBase = null, Uri? InGameBase = null)
{
    /// <summary>模擬伺服器的固定密碼，不是祕密。</summary>
    public const string MockPassword = "mock";

    public static ClientOptions FromArguments(string[] args)
    {
        var at = Array.IndexOf(args, "--mock");
        if (at < 0) return new();
        if (at + 1 >= args.Length || !Uri.TryCreate(args[at + 1], UriKind.Absolute, out var uri) || !IsLoopback(uri))
            throw new ArgumentException("--mock 後面要接 http://127.0.0.1:埠");
        return new(uri, MockPassword, uri, uri);
    }

    internal static bool IsLoopback(Uri uri) => uri.Host == "127.0.0.1" && uri.Scheme is "http" or "https";

    /// <summary>密碼和權杖只能送到本機，傳錯位址時寧可不啟動。</summary>
    internal ClientOptions Checked()
    {
        foreach (var uri in new[] { LcuBase, SgpBase, InGameBase })
            if (uri is not null && !IsLoopback(uri)) throw new ArgumentException("模擬模式只能連 127.0.0.1");
        return this;
    }

    // record 預設會把每個欄位印出來，密碼不可以跟著出現
    public override string ToString() => LcuBase is null ? "真的客戶端" : "模擬客戶端";
}

/// <summary>客戶端這次開啟的位址與密碼。每次重開都會變。</summary>
internal sealed record ClientEndpoint(Uri Base, string Password)
{
    public override string ToString() => "客戶端連線資訊（不顯示內容）";
}
