using Microsoft.JSInterop;

namespace UNAFinal.Services.Charts;

public interface IChartService : IAsyncDisposable
{
    /// <summary>Creates a chart, destroying any existing chart on the same canvas first.</summary>
    Task<bool> RenderAsync(string canvasId, ChartSpec spec);

    /// <summary>Destroys the chart on the canvas, if any.</summary>
    Task DestroyAsync(string canvasId);

    /// <summary>Forces a resize (e.g. after the WebView or a container changes size).</summary>
    Task ResizeAsync(string canvasId);

    Task DestroyAllAsync();

    /// <summary>Number of live Chart.js instances (diagnostics and tests).</summary>
    Task<int> ActiveChartCountAsync();
}

/// <summary>Dedicated Chart.js interop service. All JS calls go through wwwroot/js/una-charts.js.</summary>
public sealed class ChartService : IChartService
{
    private const string ModulePath = "./js/una-charts.js";

    private readonly IJSRuntime _js;
    private IJSObjectReference? _module;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ChartService(IJSRuntime js) => _js = js;

    private async ValueTask<IJSObjectReference> ModuleAsync()
    {
        if (_module is not null) return _module;
        await _gate.WaitAsync();
        try
        {
            return _module ??= await _js.InvokeAsync<IJSObjectReference>("import", ModulePath);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RenderAsync(string canvasId, ChartSpec spec)
    {
        var module = await ModuleAsync();
        return await module.InvokeAsync<bool>("renderChart", canvasId, spec.ToJsPayload());
    }

    public async Task DestroyAsync(string canvasId)
    {
        if (_module is null) return;
        try { await _module.InvokeAsync<bool>("destroyChart", canvasId); }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
    }

    public async Task ResizeAsync(string canvasId)
    {
        if (_module is null) return;
        await _module.InvokeVoidAsync("resizeChart", canvasId);
    }

    public async Task DestroyAllAsync()
    {
        if (_module is null) return;
        try { await _module.InvokeVoidAsync("destroyAll"); }
        catch (JSDisconnectedException) { }
    }

    public async Task<int> ActiveChartCountAsync()
    {
        var module = await ModuleAsync();
        return await module.InvokeAsync<int>("activeChartCount");
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is null) return;
        try
        {
            await _module.InvokeVoidAsync("destroyAll");
            await _module.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
        _module = null;
    }
}
