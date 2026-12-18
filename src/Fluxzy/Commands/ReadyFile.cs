// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Fluxzy.Certificates;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// Content of the file written by <c>start --ready-file</c> once the proxy accepts connections.
    /// </summary>
    public class ReadyFileContent
    {
        public int Pid { get; init; }

        public List<ReadyFileEndPoint> Endpoints { get; init; } = new();

        public string? DumpDirectory { get; init; }

        public string? OutputFile { get; init; }

        /// <summary>
        /// Path of the root CA used by this instance, exported as PEM
        /// </summary>
        public string? CaCertificatePath { get; init; }

        public DateTime StartedAt { get; init; }

        public static JsonSerializerOptions JsonOptions { get; } = new() {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public static ReadyFileContent? TryRead(string path)
        {
            try {
                return JsonSerializer.Deserialize<ReadyFileContent>(File.ReadAllText(path), JsonOptions);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) {
                return null;
            }
        }
    }

    public class ReadyFileEndPoint
    {
        public string Address { get; init; } = string.Empty;

        public int Port { get; init; }
    }

    /// <summary>
    /// Owns the ready file and the exported CA for the lifetime of a capture session.
    /// Both files are removed on dispose, so the absence of the ready file means the
    /// session is fully over (archive packed included).
    /// </summary>
    internal sealed class ReadyFile : IDisposable
    {
        private readonly string _path;
        private readonly string _caCertificatePath;

        private ReadyFile(string path, string caCertificatePath)
        {
            _path = path;
            _caCertificatePath = caCertificatePath;
        }

        public static ReadyFile Write(
            FileInfo readyFile, string instanceIdentifier,
            IEnumerable<IPEndPoint> endPoints, FluxzySetting setting, FileInfo? outputFile)
        {
            var caCertificatePath = Path.Combine(Path.GetTempPath(), "fluxzy.cli",
                $"ca-{instanceIdentifier}.pem");

            Directory.CreateDirectory(Path.GetDirectoryName(caCertificatePath)!);
            setting.CaCertificate.GetX509Certificate().ExportToPem(caCertificatePath);

            var content = new ReadyFileContent {
                Pid = Environment.ProcessId,
                Endpoints = endPoints.Select(e => new ReadyFileEndPoint {
                    Address = e.Address.ToString(),
                    Port = e.Port
                }).ToList(),
                DumpDirectory = setting.ArchivingPolicy.Type == ArchivingPolicyType.Directory
                    ? Path.GetFullPath(setting.ArchivingPolicy.Directory!)
                    : null,
                OutputFile = outputFile?.FullName,
                CaCertificatePath = caCertificatePath,
                StartedAt = DateTime.UtcNow
            };

            readyFile.Directory?.Create();

            // Write then move, a reader never sees a partial file
            var temporaryPath = readyFile.FullName + ".tmp";

            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(content, ReadyFileContent.JsonOptions));
            File.Move(temporaryPath, readyFile.FullName, true);

            return new ReadyFile(readyFile.FullName, caCertificatePath);
        }

        public void Dispose()
        {
            TryDelete(_path);
            TryDelete(_caCertificatePath);
        }

        private static void TryDelete(string path)
        {
            try {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // Nothing more to do when the file is locked or already gone
            }
        }
    }
}
