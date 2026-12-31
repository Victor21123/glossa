using System.Globalization;
using Glossa.Core.Config;

namespace Glossa.Core.Updates;

/// <summary>The words of the update check, in the style of STYLE.md (plain keyboard characters, a hyphen for a dash).</summary>
public static class UpdateTexts
{
    /// <summary>The window's notice: "Вышла Glossa 0.1.0".</summary>
    public static string Title(string version) => $"Вышла Glossa {version}";

    /// <summary>The tray menu's item while an update waits.</summary>
    public static string TrayItem(string version) => $"Доступна {version} - обновить";

    /// <summary>The first start after an update.</summary>
    public static string Updated(string version) => $"Glossa обновлена до {version}.";

    /// <summary>Why «Обновить» did not go through, and what to do about it.</summary>
    public static string For(UpdateProblem problem) => problem switch
    {
        UpdateProblem.Offline => "Нет связи с GitHub. То, что успело скачаться, сохранено: повтор продолжит с того же места.",
        UpdateProblem.NoPackage => "У этого выпуска нет файлов для обновления из программы. Скачай архив на его странице и распакуй поверх папки Glossa.",
        UpdateProblem.NotSigned => "Подпись обновления не подтвердилась, поэтому Glossa его не ставит. Попробуй позже.",
        UpdateProblem.Damaged => "Архив пришёл повреждённым и удалён. Попробуй ещё раз.",
        UpdateProblem.NoRights => "Windows не даёт менять файлы в папке программы. Перенеси папку Glossa туда, где она доступна для записи, или распакуй архив вручную.",
        UpdateProblem.NoSpace => "На диске не хватает места.",
        UpdateProblem.NotInstalled => "Новая версия не встала на этом ПК, прежняя вернулась на место. Слова и настройки не тронуты, подробности в журнале.",
        UpdateProblem.Unfinished => "Прошлое обновление не встало, а часть прежних файлов занята другой программой. Перезагрузи компьютер: при входе в Windows Glossa вернёт их на место.",
        _ => "Не получилось. Прежняя версия осталась на месте, подробности в журнале.",
    };

    /// <summary>The status line for a fresh answer.</summary>
    public static string For(UpdateOutcome outcome) => outcome.Status switch
    {
        UpdateStatus.UpToDate => "Установлена последняя версия",
        UpdateStatus.Available => $"Доступна {outcome.Release!.Version}",
        _ => "Не удалось проверить: " + outcome.Failure switch
        {
            UpdateFailure.Offline => "нет сети",
            UpdateFailure.Refused => "GitHub отказал (слишком много запросов), попробуй позже",
            UpdateFailure.NoRelease => "на GitHub пока нет выпусков",
            UpdateFailure.TooLarge => "ответ GitHub слишком большой",
            _ => "GitHub ответил не так, как ожидалось",
        },
    };

    /// <summary>The status line before any check in this run: from what the settings remember.</summary>
    public static string Summary(UpdateSettings updates, AppVersion current)
    {
        if (UpdateCheck.Pending(updates, current) is { } pending) return $"Доступна {pending.Version}";
        return updates.LastCheckUtc is { } last
            ? $"Установлена последняя версия (проверено {last.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)})"
            : "Ещё не проверялось";
    }
}
