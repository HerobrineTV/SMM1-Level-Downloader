using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;

namespace SMMDownloader.Avalonia.Models;

/// <summary>One square of the Save Editor's Coursebot grid (or of the "not in Coursebot" list).</summary>
public sealed class CoursebotCell : INotifyPropertyChanged
{
    private bool _isSelected;

    /// <summary>Coursebot position 0..119, or -1 for a course folder the Coursebot doesn't show.</summary>
    public int Position { get; init; }

    /// <summary>courseNNN folder index, or null for an empty position.</summary>
    public int? FolderIndex { get; init; }

    public string Name { get; init; } = "";

    /// <summary>Card data (code, creator, Mii, style badges) of the course in this slot.</summary>
    public SavedLevelNode? Node { get; init; }

    public bool HasCode => Node?.HasCode == true;
    public bool HasCreator => Node?.HasCreator == true;
    public Bitmap? Thumbnail { get; init; }

    public bool IsEmpty => FolderIndex == null;
    public bool HasCourse => FolderIndex != null;
    public bool HasThumbnail => Thumbnail != null;
    public string PositionText => Position >= 0 ? (Position + 1).ToString("000") : $"course{FolderIndex:000}";
    public string ToolTipText => IsEmpty ? $"Position {Position + 1}: empty" : $"{Name} (course{FolderIndex:000})";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
