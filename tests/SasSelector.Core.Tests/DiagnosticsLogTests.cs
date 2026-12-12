using SasSelector.Core.Diagnostics;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class DiagnosticsLogTests
{
    [Fact]
    public void Write_AppendsToTheDailyLogFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"sas-diag-{Guid.NewGuid():N}");
        var previousEnabled = DiagnosticsLog.Enabled;
        var previousDirectory = DiagnosticsLog.DirectoryOverride;

        try
        {
            DiagnosticsLog.DirectoryOverride = directory;
            DiagnosticsLog.Enabled = true;

            DiagnosticsLog.Write("test", "hello-diagnostics");
            DiagnosticsLog.WriteException("test", new InvalidOperationException("boom"));

            var file = Path.Combine(directory, $"sas-diag-{DateTime.Now:yyyyMMdd}.log");
            Assert.True(File.Exists(file));

            var content = File.ReadAllText(file);
            Assert.Contains("hello-diagnostics", content);
            Assert.Contains("InvalidOperationException: boom", content);
            Assert.Contains("[test", content);
        }
        finally
        {
            DiagnosticsLog.Enabled = previousEnabled;
            DiagnosticsLog.DirectoryOverride = previousDirectory;

            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
