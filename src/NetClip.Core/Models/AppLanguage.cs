namespace NetClip.Core.Models;

/// <summary>
/// User-configured UI display language preference.
/// </summary>
public enum AppLanguage
{
    /// <summary>
    /// Automatically follow the operating system UI language (Chinese -> zh-CN, others -> en-US).
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Simplified Chinese (zh-CN).
    /// </summary>
    ZhCn = 1,

    /// <summary>
    /// English (en-US).
    /// </summary>
    EnUs = 2
}
