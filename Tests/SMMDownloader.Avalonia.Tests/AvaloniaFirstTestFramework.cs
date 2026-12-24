using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: Xunit.TestFramework("SMMDownloader.Avalonia.Tests.AvaloniaFirstTestFramework", "SMMDownloader.Avalonia.Tests")]

namespace SMMDownloader.Avalonia.Tests;

/// <summary>
/// Sets up Avalonia before any test runs. Some services touch Dispatcher.UIThread (AppLog); when a parallel test did
/// that first, the dispatcher was created without a platform and its main loop crashed the whole test run.
/// </summary>
public sealed class AvaloniaFirstTestFramework : XunitTestFramework
{
    public AvaloniaFirstTestFramework(IMessageSink messageSink) : base(messageSink) => SyntheticCourse.EnsureAvalonia();
}
