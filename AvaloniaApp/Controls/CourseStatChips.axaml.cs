using Avalonia.Controls;

namespace SMMDownloader.Avalonia.Controls;

/// <summary>Course ID, clear rate, attempts, stars and downloads as chips. DataContext: a LevelInfo.</summary>
public partial class CourseStatChips : UserControl
{
    public CourseStatChips()
    {
        InitializeComponent();
    }
}
