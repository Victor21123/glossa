using Glossa.Core.Config;
using Glossa.Core.Dictionaries;

namespace Glossa.App.Setup;

/// <summary>
/// The dictionaries and level lists the first-run wizard queued (P5, 2026-10-04): installed one after another in the
/// background, owned by the app like <see cref="Ai.ModelDownloads"/> - no window has to stay open. Those already
/// installed are skipped; each one done reloads the dictionaries, so a lookup uses it at once. Runs and raises
/// <see cref="Changed"/> on the window's thread.
/// </summary>
public sealed class DictionaryDownloads(AppServices services)
{
    private readonly Queue<CatalogItem> _queue = new();
    private readonly Dictionary<string, string> _errors = [];
    private CancellationTokenSource? _cts;

    /// <summary>One started, moved, finished or failed.</summary>
    public event Action? Changed;

    /// <summary>The one installing now; null when the queue is idle.</summary>
    public CatalogItem? Current { get; private set; }

    /// <summary>Where <see cref="Current"/> is: its stage and 0..1.</summary>
    public ImportProgress? Progress { get; private set; }

    public IReadOnlyCollection<CatalogItem> Waiting => _queue;

    public bool Busy => Current is not null;

    public string? ErrorOf(string id) => _errors.GetValueOrDefault(id);

    /// <summary>Queues these, skipping what is installed or already queued, and starts if idle.</summary>
    public void Enqueue(IEnumerable<CatalogItem> items)
    {
        foreach (var item in items)
        {
            if (DictionaryCatalog.IsInstalled(item, DataPaths.Packs, DataPaths.Levels)
                || Current?.Id == item.Id || _queue.Any(q => q.Id == item.Id))
                continue;
            _errors.Remove(item.Id);
            _queue.Enqueue(item);
        }
        if (!Busy) _ = RunAsync();
    }

    /// <summary>
    /// The wizard's languages changed on the way back: these are queued, and the waiting ones no longer among them
    /// dropped (the one installing finishes - it is no harm).
    /// </summary>
    public void Want(IReadOnlyCollection<CatalogItem> items)
    {
        var keep = _queue.Where(q => items.Any(i => i.Id == q.Id)).ToList();
        _queue.Clear();
        foreach (var item in keep) _queue.Enqueue(item);
        Enqueue(items);
        Changed?.Invoke();
    }

    /// <summary>The app is closing: the one running stops (it resumes from scratch next time).</summary>
    public void CancelAll()
    {
        _queue.Clear();
        _cts?.Cancel();
    }

    private async Task RunAsync()
    {
        while (_queue.TryDequeue(out var item))
        {
            using var cts = _cts = new CancellationTokenSource();
            // Reported on this thread; the builders report from worker threads.
            var progress = new Progress<ImportProgress>(p =>
            {
                Progress = p;
                Changed?.Invoke();
            });
            try
            {
                // Inside the try: a listener that throws must not leave the queue stuck as busy.
                Current = item;
                Progress = new ImportProgress("Подготовка...", 0);
                Changed?.Invoke();
                // A rebuilt pack replaces the file in use: close it first.
                if (!item.IsLevels) services.Dictionaries.Close(item.Id);
                var ctx = new CatalogContext(services.RemoteHttp, services.DirectHttp, DataPaths.Sources, DataPaths.Packs,
                    DataPaths.Work, DataPaths.Levels, DataPaths.Cedict, progress, cts.Token);
                await Task.Run(() => DictionaryCatalog.InstallAsync(item, ctx, services.Settings.Dictionaries.KeepSources), cts.Token);
                services.Log.Info($"Dictionary installed (first run): {item.Id}");
            }
            catch (OperationCanceledException)
            {
                _queue.Clear();
            }
            catch (Exception ex)
            {
                _errors[item.Id] = ex.Message;
                services.Log.Error($"Dictionary install failed (first run): {item.Id}", ex);
            }
            finally
            {
                _cts = null; // disposed with this item; CancelAll must not reach it
                Current = null;
                Progress = null;
                services.ReloadDictionaries();
                Changed?.Invoke();
            }
        }
    }
}
