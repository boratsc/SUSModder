using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SUSModder.Core.Diagnostics;

/// <summary>
/// Produkcyjny sink diagnostyki (SUS-38 faza 2): dopisuje linie do pliku logu z czasem UTC.
/// Nigdy nie rzuca (awaria zapisu jest połykana), serializuje zapisy zamkiem, rotuje po rozmiarze
/// (log, log.1, ... log.{maxFiles-1}) i maskuje typowe sekrety (token/key/password/Bearer).
/// </summary>
public sealed class FileDiagnosticsOutput : IDiagnosticsOutput
{
    public const long DefaultMaxBytes = 2 * 1024 * 1024;
    public const int DefaultMaxFiles = 3;

    // shortcut: maska tylko po nazwie pola i "Bearer", bez wykrywania sekretów po samym kształcie wartości.
    private static readonly Regex SecretPattern = new(
        @"(?<k>(?:access[_-]?token|refresh[_-]?token|token|api[_-]?key|apikey|secret|password|passwd|pwd|authorization)""?\s*[=:]\s*""?)(?:Bearer\s+)?[^\s&;,""']+|(?<b>Bearer\s+)[A-Za-z0-9._~+/=-]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    private readonly object _gate = new();
    private readonly string _path;
    private readonly long _maxBytes;
    private readonly int _maxFiles;

    public FileDiagnosticsOutput(string path, long maxBytes = DefaultMaxBytes, int maxFiles = DefaultMaxFiles)
    {
        _path = path;
        _maxBytes = Math.Max(1, maxBytes);
        _maxFiles = Math.Max(1, maxFiles);
    }

    public string Path => _path;

    public void Write(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        try
        {
            var text = $"{DateTime.UtcNow:yyyy-MM-dd'T'HH:mm:ss.fff'Z'} {Mask(line).ReplaceLineEndings(" | ")}{System.Environment.NewLine}";
            lock (_gate)
            {
                var dir = System.IO.Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                RotateIfNeeded(Encoding.UTF8.GetByteCount(text));
                File.AppendAllText(_path, text, Encoding.UTF8);
            }
        }
        catch
        {
            // Log nie może zmienić przepływu aplikacji.
        }
    }

    internal static string Mask(string line)
    {
        try
        {
            return SecretPattern.Replace(line, m => m.Groups["k"].Success ? m.Groups["k"].Value + "***" : m.Groups["b"].Value + "***");
        }
        catch (RegexMatchTimeoutException)
        {
            return "[zamaskowano: timeout maski]";
        }
    }

    private void RotateIfNeeded(int incomingBytes)
    {
        var info = new FileInfo(_path);
        if (!info.Exists || info.Length + incomingBytes <= _maxBytes) return;

        if (_maxFiles == 1)
        {
            File.Delete(_path);
            return;
        }

        File.Delete($"{_path}.{_maxFiles - 1}");
        for (var i = _maxFiles - 2; i >= 1; i--)
        {
            var from = $"{_path}.{i}";
            if (File.Exists(from)) File.Move(from, $"{_path}.{i + 1}");
        }
        File.Move(_path, $"{_path}.1");
    }
}
