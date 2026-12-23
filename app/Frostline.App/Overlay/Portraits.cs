using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Frostline.App.Overlay;

/// <summary>浮窗用的英雄頭像和裝備圖示。只在畫面執行緒上使用。</summary>
sealed class Portraits(IStatsSource stats)
{
    readonly Dictionary<int, ImageSource?> pictures = [];
    public event Action? Loaded;

    public ImageSource? Get(int champion) => pictures.GetValueOrDefault(champion);

    /// <summary>抓名單上還沒有的頭像。對局中 StatsSource 會自己改成只用存過的檔案。</summary>
    public async Task LoadAsync(IEnumerable<int> champions)
    {
        var missing = champions.Where(c => c > 0 && !pictures.ContainsKey(c)).Distinct().ToList();
        if (missing.Count == 0) return;
        foreach (var id in missing) pictures[id] = null; // 先占位，下一次更新不會重抓
        try
        {
            var names = await stats.GetChampionNamesAsync();
            foreach (var id in missing)
                if (names.TryGetValue(id, out var info) && await stats.GetAssetAsync(info.IconPath) is { } file)
                {
                    pictures[id] = await Task.Run(() => Decode(file.Bytes, 72)); // 4K 時頭像直徑 56 像素，留一點餘裕
                    Loaded?.Invoke();
                }
        }
        catch (Exception e)
        {
            Log.Warn($"浮窗的英雄頭像沒有抓到，先用問號代替：{e.GetType().Name}");
            foreach (var id in missing.Where(id => pictures[id] is null)) pictures.Remove(id);
        }
    }

    /// <summary>核心裝備的圖。少一張就都不要，免得看起來像少一件。</summary>
    public async Task<IReadOnlyList<ImageSource>> IconsAsync(IReadOnlyList<string> paths)
    {
        try
        {
            var icons = new List<ImageSource>();
            foreach (var path in paths)
            {
                if (await stats.GetAssetAsync(path) is not { } file) return [];
                icons.Add(await Task.Run(() => Decode(file.Bytes, 64))); // 原圖就這麼大
            }
            return icons;
        }
        catch (Exception e) { Log.Warn($"裝備圖示讀不到，這次不提醒換出裝：{e.GetType().Name}"); return []; }
    }

    static BitmapSource Decode(byte[] bytes, int width)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = width;
        image.StreamSource = new MemoryStream(bytes);
        image.EndInit();
        image.Freeze();
        return image;
    }

    public void Clear() => pictures.Clear();
}
