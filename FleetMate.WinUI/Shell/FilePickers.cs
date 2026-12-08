using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// The system file pickers, tied to the app window so they open in front of it.
/// Nothing here reads or writes the files: it returns the paths the person chose.
/// </summary>
internal static class FilePickers
{
    private static nint Window => WindowNative.GetWindowHandle(App.Current.Window);

    /// <summary>Files to attach; empty when the person cancels.</summary>
    public static async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, Window);
        var files = await picker.PickMultipleFilesAsync();
        return files.Select(f => f.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
    }

    /// <summary>One file with one of <paramref name="extensions"/> (or any file when none are given); null when the person cancels.</summary>
    public static async Task<string?> PickFileAsync(params string[] extensions)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        if (extensions.Length == 0) picker.FileTypeFilter.Add("*");
        foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
        InitializeWithWindow.Initialize(picker, Window);
        StorageFile? file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    /// <summary>
    /// Where to save <paramref name="fileName"/> (already made safe by Core), starting in
    /// Downloads where a browser download would go; null when the person cancels.
    /// </summary>
    public static async Task<string?> PickSavePathAsync(string fileName, string extension)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
            SuggestedFileName = fileName,
        };
        picker.FileTypeChoices.Add(extension == "." ? "File" : $"{extension.TrimStart('.').ToUpperInvariant()} file", new List<string> { extension });
        InitializeWithWindow.Initialize(picker, Window);
        StorageFile? file = await picker.PickSaveFileAsync();
        return file?.Path;
    }
}
