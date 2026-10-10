using Vortice.DXGI;

namespace Glossa.App.Setup;

/// <summary>What the first-run wizard reads of the PC to recommend a model (P5, 2026-10-04).</summary>
public static class Hardware
{
    /// <summary>
    /// The video card: of the adapters, the one with the most memory of its own (a laptop's discrete card over its
    /// integrated one), any maker - NVIDIA, AMD, Intel; software adapters are skipped. (null, -1) when none answers.
    /// </summary>
    public static (string? Name, long VramMb) Gpu()
    {
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            string? name = null;
            long best = -1;
            for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
            {
                using (adapter)
                {
                    var d = adapter.Description1;
                    if ((d.Flags & AdapterFlags.Software) != 0) continue;
                    var mb = (long)((ulong)d.DedicatedVideoMemory >> 20);
                    if (mb <= best) continue;
                    best = mb;
                    name = d.Description.Trim();
                }
            }
            return (name, best);
        }
        catch (Exception)
        {
            return (null, -1); // no DXGI answer: the wizard says it could not tell and leaves the choice open
        }
    }
}
