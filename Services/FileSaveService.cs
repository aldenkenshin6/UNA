using Microsoft.JSInterop;
using UNAFinal.Core.Services;

namespace UNAFinal.Services;

public sealed record SaveOutcome(bool Saved, string Message, string? SavedPath = null);

/// <summary>Saves exported Excel and PDF files to disk cleanly on MAUI platforms (with JS fallback).</summary>
public sealed class FileSaveService
{
    private readonly IJSRuntime _js;

    public FileSaveService(IJSRuntime js) => _js = js;

    public async Task<SaveOutcome> SaveAsync(ExportFile file)
    {
        var exportDirOverride = Environment.GetEnvironmentVariable("UNA_EXPORT_DIR");
        if (!string.IsNullOrWhiteSpace(exportDirOverride))
        {
            var dir = exportDirOverride.Trim();
            Directory.CreateDirectory(dir);
            var safeName = Path.GetFileName(file.FileName);
            var path = Path.Combine(dir, safeName);
            await File.WriteAllBytesAsync(path, file.Content);
            return new SaveOutcome(true, $"Export saved to {path}", path);
        }

#if WINDOWS
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            var ext = Path.GetExtension(file.FileName);
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.SuggestedFileName = Path.GetFileNameWithoutExtension(file.FileName);
            picker.FileTypeChoices.Add(ext.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) ? "Excel Workbook" : "PDF Document",
                new List<string> { ext });

            var window = Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
            if (window is not null)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                var storageFile = await picker.PickSaveFileAsync();
                if (storageFile is null)
                    return new SaveOutcome(false, "Export cancelled.");

                await File.WriteAllBytesAsync(storageFile.Path, file.Content);
                return new SaveOutcome(true, $"Export saved to {storageFile.Path}", storageFile.Path);
            }
        }
        catch
        {
            // Fall through to Downloads folder / JS fallback if picker cannot open.
        }
#endif
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(dir)) dir = FileSystem.AppDataDirectory;
            var path = Path.Combine(dir, file.FileName);
            await File.WriteAllBytesAsync(path, file.Content);
            return new SaveOutcome(true, $"Export saved to {path}", path);
        }
        catch
        {
            var module = await _js.InvokeAsync<IJSObjectReference>("import", "./js/una-ui.js");
            await module.InvokeVoidAsync("downloadBase64", file.FileName, file.ContentType, Convert.ToBase64String(file.Content));
            return new SaveOutcome(true, $"Export downloaded as {file.FileName}");
        }
    }
}
