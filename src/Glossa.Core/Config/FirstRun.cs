using Glossa.Core.Llm;

namespace Glossa.Core.Config;

/// <summary>
/// Whether the first-run wizard comes (P5, 2026-10-04): only on a fresh install. The flag alone is not trusted - a user
/// who deleted settings.json but has words, dictionaries or a model is not new (the library file itself is made at the first start).
/// </summary>
public static class FirstRun
{
    public static bool IsNeeded(AppSettings settings, bool hasWords, int packsInstalled) =>
        !settings.SetupDone && !hasWords && packsInstalled == 0
        && !ModelCatalog.Items.Any(m => settings.LocalAi.HasModel(m.Profile));
}
