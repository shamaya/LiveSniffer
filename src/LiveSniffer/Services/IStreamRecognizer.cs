namespace LiveSniffer.Services;

/// <summary>把一个 URL / Content-Type 归类为已知视频流类型，非目标流返回 null。</summary>
public interface IStreamRecognizer
{
    string? Classify(string url, string? contentType = null);
}
