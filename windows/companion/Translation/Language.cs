using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SuperAssist;

internal sealed record Language(string Code, string Name)
{
    public static readonly Language Detect = new("", "自动识别");
    public static readonly Language AutoTarget = new("", "自动中英互译");
    public static readonly Language Chinese = new("zh-Hans", "简体中文");
    public static readonly Language English = new("en", "英语");
    public bool IsChinese => Code == "zh" || Code.StartsWith("zh-", StringComparison.Ordinal);
    public bool IsEnglish => Code == "en";
    public bool IsAutomatic => Code == "";
    public override string ToString() => Name;
    public string Description => IsAutomatic ? "根据原文自动判定" : $"{Name} ({Code})";
    public static readonly Language[] Local = { Chinese, English };
    private static readonly Language[] Popular = {
        Chinese, English, new("zh-Hant", "繁體中文"), new("ja", "日语"), new("ko", "韩语"),
        new("fr", "法语"), new("es", "西班牙语"), new("de", "德语"), new("it", "意大利语"),
        new("pt", "葡萄牙语"), new("pt-BR", "巴西葡萄牙语"), new("ru", "俄语"), new("ar", "阿拉伯语"),
        new("vi", "越南语"), new("th", "泰语"), new("id", "印度尼西亚语"), new("ms", "马来语"),
        new("hi", "印地语"), new("tr", "土耳其语"), new("nl", "荷兰语"), new("pl", "波兰语")
    };
    private static readonly Lazy<Language[]> Catalog = new(() => Popular.Concat(
        CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .Where(c => c.Name.Length > 1 && c.Name is not ("zh" or "zh-CHS" or "zh-CHT"))
            .OrderBy(c => c.DisplayName)
            .Select(c => new Language(c.Name, c.DisplayName + " · " + c.Name)))
        .DistinctBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToArray());
    public static IReadOnlyList<Language> All => Catalog.Value;

    public static Language ResolveTarget(Language from, Language to, string input)
    {
        if (!to.IsAutomatic) return to;
        if (from.IsAutomatic)
            return DraftTranslator.ToEnglish(input, TranslationMode.Auto) ? English : Chinese;
        return from.IsChinese ? English : Chinese;
    }

    public static TranslationMode OfflineDirection(Language from, Language to, string input)
    {
        var target = ResolveTarget(from, to, input);
        if ((!from.IsAutomatic && !Local.Contains(from)) || !Local.Contains(target))
            throw new InvalidDataException("离线仅支持简体中文和英语。其他语言请切换到 AI。");
        if (from == target) throw new InvalidDataException("请选择不同的原文和译文语言。");
        return target == English ? TranslationMode.English : TranslationMode.Chinese;
    }
}
