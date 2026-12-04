namespace LiveSniffer.Services;

/// <summary>定位 ffmpeg 可执行文件：用户设置 → 程序目录 tools/ → PATH → WinGet 等常见位置。找不到返回 null。</summary>
public interface IFfmpegLocator
{
    string? Find();

    /// <summary>记住用户手动选择的 ffmpeg 路径（写入 settings.json，下次优先）。</summary>
    void SavePreference(string ffmpegPath);
}
