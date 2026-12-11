using System;
using System.IO;
using SUSModder.Core.Data;
using Xunit;

namespace SUSModder.Tests.Data;

/// <summary>
/// Diagnostyka startowa (SUS-40): numer nieudanej migracji trafia do error.log tylko z
/// udokumentowanego klucza i int w poprawnym zakresie. Testy nie dotykają rzeczywistego error.log.
/// </summary>
public sealed class StartupMigrationDiagnosticsTests
{
    [Fact]
    public void MarkedFailure_ReportsVersion()
    {
        var ex = new InvalidOperationException("boom");
        MigrationFailureInfo.Mark(ex, 12);

        Assert.True(MigrationFailureInfo.TryGetVersion(ex, out var version));
        Assert.Equal(12, version);
        Assert.Equal(12, (int)ex.Data[MigrationFailureInfo.ExceptionDataKey]!); // ten sam obiekt, typ i Message
        Assert.Equal("boom", ex.Message);
    }

    [Fact]
    public void MissingKey_ReportsNothing()
    {
        var ex = new InvalidOperationException("no metadata");
        Assert.False(MigrationFailureInfo.TryGetVersion(ex, out _));
        Assert.False(MigrationFailureInfo.TryGetVersion(null, out _));
    }

    [Theory]
    [InlineData("12")]        // string zamiast int
    [InlineData(12L)]         // long zamiast int
    [InlineData(0)]           // poza zakresem (dolna granica)
    [InlineData(1)]           // bootstrap v1 nie przechodzi przez RunMigration
    [InlineData(25)]          // poza zakresem (powyżej znanych migracji)
    [InlineData("not a number")]
    public void WrongTypeOrRange_ReportsNothing(object value)
    {
        var ex = new InvalidOperationException("bad metadata");
        ex.Data[MigrationFailureInfo.ExceptionDataKey] = value;
        Assert.False(MigrationFailureInfo.TryGetVersion(ex, out _));
    }

    [Fact]
    public void Mark_IgnoresOutOfRangeAndKeepsExistingValue()
    {
        var ex = new InvalidOperationException("range");
        MigrationFailureInfo.Mark(ex, 0);
        Assert.False(ex.Data.Contains(MigrationFailureInfo.ExceptionDataKey));

        ex.Data[MigrationFailureInfo.ExceptionDataKey] = 7;
        MigrationFailureInfo.Mark(ex, 9); // nie nadpisuje istniejącej wartości
        Assert.Equal(7, (int)ex.Data[MigrationFailureInfo.ExceptionDataKey]!);
    }

    [Fact]
    public void AppendStartupError_MarkedFailure_KeepsExistingContentAndAddsVersionLine()
    {
        var path = NewTempFilePath();
        try
        {
            File.WriteAllText(path, "wcześniejszy wpis" + Environment.NewLine);
            var ex = new InvalidOperationException("boom");
            MigrationFailureInfo.Mark(ex, 12);

            Assert.True(SUSModder.App.AppendStartupError(path, ex));

            var written = File.ReadAllText(path);
            Assert.StartsWith("wcześniejszy wpis" + Environment.NewLine, written);
            Assert.Contains("InvalidOperationException: boom", written);
            Assert.Contains("Nieudana migracja schematu: v12", written);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AppendStartupError_UnmarkedFailure_KeepsOriginalTextWithoutVersionLine()
    {
        var path = NewTempFilePath();
        try
        {
            var ex = new InvalidOperationException("no metadata");

            Assert.True(SUSModder.App.AppendStartupError(path, ex));

            var written = File.ReadAllText(path);
            Assert.Contains("InvalidOperationException: no metadata", written);
            Assert.DoesNotContain("Nieudana migracja schematu", written);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AppendStartupError_BootstrapFailure_AddsBootstrapLineWithoutFakeVersion()
    {
        var path = NewTempFilePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            var ex = new InvalidOperationException("bootstrap boom");
            MigrationFailureInfo.MarkBootstrap(ex);

            Assert.True(SUSModder.App.AppendStartupError(path, ex));

            var written = File.ReadAllText(path);
            Assert.Contains("InvalidOperationException: bootstrap boom", written);
            Assert.Contains("Nieudane przygotowanie bazy danych", written);
            Assert.DoesNotContain("bootstrap", written.Split("Nieudane przygotowanie")[1]); // prosty tekst
            Assert.DoesNotContain("Nieudana migracja schematu", written); // brak mu numeru v1
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AppendStartupError_InvalidPath_ReportsFailureWithoutThrowing()    {
        // Katalog nie istnieje i nie jest tworzony przez helper (tworzenie należy do catch-a).
        var path = Path.Combine(Path.GetTempPath(), "SUSModder.Tests", Guid.NewGuid().ToString("N"), "error.log");
        var ex = new InvalidOperationException("boom");
        MigrationFailureInfo.Mark(ex, 12);

        Assert.False(SUSModder.App.AppendStartupError(path, ex));
    }

    [Fact]
    public void AppendStartupError_UnreadableMetadata_StillWritesOriginalException()
    {
        var path = NewTempFilePath();
        try
        {
            var ex = new UnreadableMetadataException();
            Assert.True(SUSModder.App.AppendStartupError(path, ex));
            var written = File.ReadAllText(path);
            Assert.Contains("original failure", written);
            Assert.DoesNotContain("Nieudana migracja schematu", written);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class UnreadableMetadataException : Exception
    {
        public override System.Collections.IDictionary Data => throw new InvalidOperationException("metadata failure");
        public override string ToString() => "original failure";
    }

    private static string NewTempFilePath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SUSModder.Tests");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, Guid.NewGuid().ToString("N") + ".log");
    }
}
