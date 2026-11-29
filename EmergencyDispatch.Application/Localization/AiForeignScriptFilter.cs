using System.Text.RegularExpressions;

namespace EmergencyDispatch.Application.Localization;

/// <summary>
/// Mô tả AI chỉ được là tiếng Việt / tiếng Anh. Qwen-VL (local LoRA lẫn OpenRouter) đôi khi chêm tiếng Trung giữa câu,
/// VD "…cho thấy một vụ hỏa hoạn结构性重大。火灾正在吞噬多个楼层。". Lớp này bỏ các đoạn chữ ngoài bảng Latin
/// (cũng áp dụng khi đọc lại kết quả cũ đã lưu); ai_service.py chặn ngay lúc sinh bằng LatinScriptOnly
/// </summary>
public static partial class AiForeignScriptFilter
{
    // Hy Lạp, Kirin, Armenia → Myanmar/Hàn Jamo..., Hy Lạp mở rộng, CJK (Trung, Nhật, "。，"), Hàn, toàn khổ,
    // emoji / CJK mở rộng (cặp surrogate). Giữ U+1E00–1EFF (chữ Việt có dấu: ạ ả ấ ệ ở ự...)
    private const string ForeignChar =
        @"(?:[Ͱ-ϿЀ-ԯ԰-᷿ἀ-῿⺀-꓏ꥠ-꥿가-퟿" +
        @"豈-﫿︰-﹏＀-￯]|[\uD800-\uDBFF][\uDC00-\uDFFF])";

    [GeneratedRegex(ForeignChar)]
    private static partial Regex ForeignCharRegex();

    [GeneratedRegex(ForeignChar + @"+(?:[\s\d.,;:!?()""'-]*" + ForeignChar + "+)*")]
    private static partial Regex ForeignRunRegex();

    [GeneratedRegex("[。！？．]")]
    private static partial Regex CjkSentenceEndRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"\s+([.,;:!?])")]
    private static partial Regex SpaceBeforePunctuationRegex();

    [GeneratedRegex(@"([.,;:!?])(?:\s*[.,;:!?])+")]
    private static partial Regex RepeatedPunctuationRegex();

    [GeneratedRegex(@"([.!?]\s+)(\p{Ll})")]
    private static partial Regex SentenceStartRegex();

    public static bool HasForeignScript(string? text) => !string.IsNullOrEmpty(text) && ForeignCharRegex().IsMatch(text);

    /// <summary>
    /// Bỏ các đoạn chữ ngoài bảng Latin. Văn bản sạch trả nguyên; phần còn lại quá ít (đa số là chữ nước ngoài) → null
    /// </summary>
    public static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (!HasForeignScript(text)) return text;

        var foreignChars = ForeignCharRegex().Matches(text).Count;
        var keptLetters = ForeignCharRegex().Replace(text, "").Count(char.IsLetter);

        var cleaned = ForeignRunRegex().Replace(text, m => CjkSentenceEndRegex().IsMatch(m.Value) ? ". " : " ");
        cleaned = SpacesRegex().Replace(cleaned, " ");
        cleaned = SpaceBeforePunctuationRegex().Replace(cleaned, "$1");
        cleaned = RepeatedPunctuationRegex().Replace(cleaned, "$1").Trim(' ', ',', ';', ':');
        cleaned = SentenceStartRegex().Replace(cleaned, m => m.Groups[1].Value + char.ToUpperInvariant(m.Groups[2].Value[0]));

        var words = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (words < 4 || keptLetters < foreignChars) return null;
        return cleaned[^1] is '.' or '!' or '?' ? cleaned : cleaned + ".";
    }
}
