using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.Specialized;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15.4.1: Folder-Tree result cards are dropdowns (collapsible) with an empty state, so an unscanned tree no longer
/// shows two bare header bars (the "Folders &amp; files by size" / "Top largest files" empty-box bug).
/// </summary>
public sealed partial class ToolsViewModel
{
    [ObservableProperty] private bool _isFolderTreeEntriesOpen = true;
    [ObservableProperty] private bool _isLargestFilesOpen = true;
    [ObservableProperty] private bool _hasFolderTreeEntries;
    [ObservableProperty] private bool _hasLargestFiles;

    [RelayCommand] private void ToggleFolderTreeEntries() => IsFolderTreeEntriesOpen = !IsFolderTreeEntriesOpen;
    [RelayCommand] private void ToggleLargestFiles() => IsLargestFilesOpen = !IsLargestFilesOpen;

    private bool _folderTreeUiWired;

    /// <summary>Called once from the constructor: keeps the empty/has flags in step with the collections.</summary>
    internal void WireFolderTreeUi()
    {
        if (_folderTreeUiWired) return;
        _folderTreeUiWired = true;
        FolderTreeEntries.CollectionChanged += OnFolderTreeEntriesChanged;
        LargestFiles.CollectionChanged += OnLargestFilesChanged;
    }

    private void OnFolderTreeEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => HasFolderTreeEntries = FolderTreeEntries.Count > 0;

    private void OnLargestFilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => HasLargestFiles = LargestFiles.Count > 0;
}
