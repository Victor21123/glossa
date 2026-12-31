using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Glossa.App.ViewModels;
using Glossa.Core.Config;
using Glossa.Core.Llm;

namespace Glossa.App.Views.Settings;

/// <summary>A model in the list of a service.</summary>
public sealed record ModelChoice(string Id, string Title, string? Note, bool Chosen, StructuredOutputMode Structured, bool Sees);

/// <summary>OpenRouter, OpenAI or DeepSeek on the page «ИИ и модели»: its key and its model, nothing else to fill in.</summary>
public sealed class CloudServiceEditor(CloudService service, AppServices services, SettingsViewModel model) : ObservableObject
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    private bool _isOpen, _replacing, _checking, _picking, _all, _loading;
    private string _search = "", _pendingKey = "";
    private string? _ok, _warn, _listError;
    private IReadOnlyList<ListedModel>? _listed;

    public CloudService Service { get; } = service;
    public string Name => Service.Name;

    public string Note => Service == CloudServices.OpenRouter ? "Один ключ для GPT, DeepSeek, Gemini, Claude и других моделей"
        : Service == CloudServices.OpenAi ? "Модели GPT напрямую. Подписка ChatGPT не подходит, нужен ключ API"
        : $"Модели {Service.Name} напрямую";

    /// <summary>The settings entry behind the service: the first one at its address; null before a key was entered.</summary>
    public CustomEndpoint? Endpoint => services.Settings.CustomEndpoints.FirstOrDefault(e => Service.Is(e.BaseUrl));

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            _isOpen = value;
            if (!value)
            {
                _picking = _replacing = false;
                _ok = _warn = null;
            }
            Refresh();
        }
    }

    // ---- The key ----

    public bool HasKey => Endpoint is { } e && services.Keys.Has(e.Name);
    public bool NoKey => !HasKey;
    public string KeyState => Endpoint?.CheckedUtc is null ? "ключ сохранён" : "ключ работает";
    public bool ShowsKey => HasKey && !_replacing;
    public bool AsksKey => !ShowsKey;
    public string KeyHint => HasKey ? "Новый ключ" : $"Вставь ключ {Name}";
    public string ConnectLabel => _checking ? "Проверяю..." : HasKey ? "Заменить" : "Подключить";
    public bool CanConnect => !_checking;

    /// <summary>Typed, not yet stored.</summary>
    public string PendingKey
    {
        get => _pendingKey;
        set
        {
            _pendingKey = value;
            OnPropertyChanged(nameof(NoKeyTyped));
        }
    }

    public bool NoKeyTyped => _pendingKey.Length == 0;

    public string? Ok => _ok;
    public bool HasOk => _ok is not null;
    public string? Warn => _warn;
    public bool HasWarn => _warn is not null;

    private void Say(string? ok, string? warn)
    {
        (_ok, _warn) = (ok, warn);
        Refresh();
    }

    internal void PreviewSays(string? ok, string? warn) => Say(ok, warn);

    public void AskKey(bool replace)
    {
        _replacing = replace;
        PendingKey = "";
        Say(null, null);
    }

    /// <summary>The key is tried on one line before it is kept: a wrong one never replaces a working one.</summary>
    public async Task ConnectAsync()
    {
        var key = PendingKey.Trim();
        if (key.Length == 0 || key.Any(c => c is <= ' ' or > '~'))
        {
            Say(null, key.Length == 0 ? "Вставь ключ в поле слева." : "В ключе лишние знаки: скопируй его целиком, он начинается с sk-.");
            return;
        }
        _checking = true;
        Say(null, null);
        try
        {
            var endpoint = Endpoint;
            var first = Service.Models[0];
            var used = endpoint?.Model is { Length: > 0 } m ? m : first.Id;
            var trial = new LlmEndpoint(Name, LlmProviderKind.OpenAiCompatible, endpoint?.BaseUrl ?? Service.BaseUrl, used, key, endpoint?.Structured ?? Service.Structured);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var sw = Stopwatch.StartNew();
            var reply = await new OpenAiCompatibleClient(services.RemoteHttp, trial).CompleteAsync(new LlmRequest(
                [new LlmMessage("user", "Translate into Russian, reply with the translation only: You should reconsider your position, mortal.")],
                MaxTokens: 80), limit.Token);
            if (reply.Trim().Length == 0) throw new LlmException($"{Name}: пустой ответ, повтори");
            var seconds = sw.Elapsed.TotalSeconds;

            if (endpoint is null)
            {
                var name = Name;
                for (var n = 2; services.Settings.CustomEndpoints.Any(x => x.Name == name); n++) name = $"{Name} {n}";
                endpoint = new CustomEndpoint { Name = name, BaseUrl = Service.BaseUrl, Structured = Service.Structured, SeesPictures = first.Sees };
                services.Settings.CustomEndpoints.Add(endpoint);
            }
            endpoint.Model = used;
            endpoint.CheckedUtc = DateTime.UtcNow;
            services.Keys.Set(endpoint.Name, key);
            _replacing = false;
            PendingKey = "";
            services.Ai.Reset(); // clients made with the old key must not be reused
            model.EndpointsChanged();
            model.Flush();
            Say(string.Format(Russian, "Работает: \"{0}\" за {1:0.0} с", reply.Trim(), seconds), null);
        }
        catch (Exception ex)
        {
            Say(null, ex is LlmException { Status: 401 }
                ? $"{Name} не принял ключ, он не сохранён. Скопируй его целиком, он начинается с sk-."
                : (ex is LlmException ? ex.Message : "Не получилось: " + ex.Message).TrimEnd('.') + ". Ключ не сохранён.");
            services.Log.Warn($"{Name} key check: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _checking = false;
            Refresh();
        }
    }

    public void Forget()
    {
        if (Endpoint is not { } endpoint) return;
        services.Keys.Set(endpoint.Name, null);
        services.Settings.CustomEndpoints.Remove(endpoint);
        services.Ai.Reset();
        model.EndpointsChanged(); // engines that pointed at it go back to the local model
        AskKey(false);
    }

    // ---- The model ----

    public string ModelId => Endpoint?.Model ?? "";
    public string ModelTitle => Endpoint is { } e ? Title(e) : "";

    /// <summary>"GPT-6 Luna" for a model Glossa knows, else its name without the maker.</summary>
    public static string Title(CustomEndpoint endpoint) =>
        CloudServices.Of(endpoint.BaseUrl)?.Models.FirstOrDefault(m => m.Id == endpoint.Model)?.Title
        ?? (endpoint.Model.Length == 0 ? endpoint.Name : endpoint.Model[(endpoint.Model.LastIndexOf('/') + 1)..]);

    public bool PicksModel => _picking;
    public bool ShowsModel => !_picking;

    public void OpenModels()
    {
        (_picking, _all, _search) = (true, false, "");
        Refresh();
    }

    public void CloseModels()
    {
        _picking = false;
        Refresh();
    }

    /// <summary>Typing looks through all the models of the service, not only the ones shown.</summary>
    public string Search
    {
        get => _search;
        set
        {
            _search = value;
            Refresh();
            if (value.Trim().Length > 0 && _listed is null && !_loading && _listError is null) _ = LoadAsync();
        }
    }

    public IReadOnlyList<ModelChoice> Models
    {
        get
        {
            var words = _search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var fast = Service.Models.Select(m => new ModelChoice(m.Id, m.Title, m.Note, m.Id == ModelId, Service.Structured, m.Sees)).ToList();
            var all = (_listed ?? []).Where(l => fast.All(f => f.Id != l.Id))
                .Select(l => new ModelChoice(l.Id, l.Title, null, l.Id == ModelId, l.Structured, l.Sees)).ToList();
            if (words.Length > 0)
                return fast.Concat(all).Where(c => words.All(w => c.Title.Contains(w, StringComparison.OrdinalIgnoreCase) || c.Id.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
            if (_all) return [.. fast, .. all];
            // The chosen one is always in sight, also when it is none of the fast ones.
            return fast.Any(f => f.Chosen) || ModelId.Length == 0 ? fast : [new ModelChoice(ModelId, ModelTitle, null, true, Endpoint!.Structured, Endpoint.SeesPictures), .. fast];
        }
    }

    /// <summary>The typed name as a model of its own, for when the list of the service cannot be loaded.</summary>
    public ModelChoice? Typed => _listError is not null && _search.Trim() is { Length: > 0 } id ? new ModelChoice(id, id, null, false, Service.Structured, false) : null;

    public bool CanShowAll => !_all && !_loading && _search.Trim().Length == 0;
    public string AllLabel => _listed is { } l ? $"Все модели {Name}, {l.Count}" : $"Все модели {Name}";
    public string? ListNote => _loading ? "Загружаю список моделей..."
        : _listError is not null && (_all || _search.Trim().Length > 0) ? _listError
        : Models.Count == 0 ? "Такой модели нет." : null;
    public bool HasListNote => ListNote is not null;

    public async Task ShowAllAsync()
    {
        (_all, _listError) = (true, null);
        if (_listed is null) await LoadAsync();
        else Refresh();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        Refresh();
        try
        {
            _listed = await ModelList.FetchAsync(services.RemoteHttp, Service, Endpoint is { } e ? services.Keys.Get(e.Name) : null, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _listError = $"Список моделей не загрузился: {ex switch
            {
                OperationCanceledException => "нет ответа",
                HttpRequestException { StatusCode: { } code } => $"{Name} ответил {(int)code}",
                HttpRequestException => "нет связи",
                _ => ex.Message,
            }}. Можно вписать название и нажать Enter.";
            services.Log.Warn($"{Name} models: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _loading = false;
            Refresh();
        }
    }

    public void Pick(ModelChoice choice)
    {
        if (Endpoint is not { } endpoint) return;
        (endpoint.Model, endpoint.Structured, endpoint.SeesPictures) = (choice.Id, choice.Structured, choice.Sees);
        services.Ai.Reset();
        model.EndpointsChanged();
        CloseModels();
    }

    private void Refresh() => OnPropertyChanged(string.Empty);
}
