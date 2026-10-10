using System.Globalization;
using Glossa.App.Ai;
using Glossa.App.Views.Settings;
using Glossa.Core.Llm;

namespace Glossa.App.Setup;

/// <summary>
/// What is downloading in the background, worded for «Главная», the title bar and the tray (P5, 2026-10-04): after the
/// first-run wizard the model can take an hour, and "не скачана" would read as if nothing were happening.
/// </summary>
public static class DownloadStatus
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>"скачивается, 13%" while the key downloads (a model's profile, the eyes, the engine); null when it does not.</summary>
    public static string? Of(AppServices services, string key) => services.ModelDownloads.ProgressOf(key) is not { } p ? null
        : p.Verifying ? "проверяется"
        : string.Format(Russian, "скачивается, {0:0}%", 100.0 * p.Done / Math.Max(1, p.Total));

    /// <summary>Every download now, one line each: the models, the eyes, the engine, the dictionary being built.</summary>
    public static List<string> Running(AppServices services)
    {
        var lines = new List<string>();
        var models = services.ModelDownloads;
        foreach (var key in ModelCatalog.Items.Select(m => m.Profile).Append(ModelCatalog.EyesKey).Append(ModelDownloads.Runtime))
        {
            if (models.ProgressOf(key) is not { } p) continue;
            var title = key switch
            {
                ModelDownloads.Runtime => "Движок llama.cpp",
                ModelCatalog.EyesKey => "Глаза",
                _ => ProfileTile.Title(key),
            };
            lines.Add(p.Verifying ? $"{title}: проверка файла"
                : string.Format(Russian, "{0}: {1} из {2}", title, Size(p.Done), Size(p.Total)));
        }
        var dictionaries = services.DictionaryDownloads;
        if (dictionaries.Current is { } item)
            lines.Add(string.Format(Russian, "Словарь {0}: {1:0%}", item.IsLevels ? "уровней" : item.Title.Split(" - ")[0], dictionaries.Progress?.Fraction ?? 0)
                      + (dictionaries.Waiting.Count > 0 ? $", ещё {dictionaries.Waiting.Count} в очереди" : ""));
        return lines;
    }

    /// <summary>
    /// "Глаза: не скачалось (сеть недоступна)": a failed download worded as the other rows ("Глаза: 2,1 из 3,4 ГБ"), the
    /// reason in brackets and in lower case. <paramref name="error"/> is the full text of <see cref="ModelDownloads.ErrorOf"/>,
    /// which «Настройки» show as it is and the wizard keeps in a tooltip.
    /// </summary>
    public static string Failed(string title, string error)
    {
        var reason = error.Trim();
        var cut = reason.IndexOfAny(['\r', '\n']);
        if (cut >= 0) reason = reason[..cut];
        foreach (var prefix in new[] { ModelDownloads.FailedPrefix, ModelDownloads.FailedPrefix.TrimEnd() })
            if (reason.StartsWith(prefix, StringComparison.Ordinal)) { reason = reason[prefix.Length..]; break; }
        reason = reason.Trim().TrimEnd('.');
        if (reason.Length > 80) reason = reason[..80].TrimEnd() + "...";
        // Lower case only a Russian sentence's first letter: "Hugging Face" and English messages stay as they are.
        if (reason.Length > 1 && reason[0] is >= '\u0410' and <= '\u042F' && !char.IsUpper(reason[1])) reason = char.ToLower(reason[0], Russian) + reason[1..];
        return reason.Length == 0 ? $"{title}: не скачалось" : $"{title}: не скачалось ({reason})";
    }

    private static string Size(long bytes) => bytes >= 1_000_000_000
        ? string.Format(Russian, "{0:0.0} ГБ", bytes / 1e9)
        : string.Format(Russian, "{0:0} МБ", bytes / 1048576.0);
}
