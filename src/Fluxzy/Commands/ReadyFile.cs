// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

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

        /// <summary>
        /// The system root certificates followed by the root CA, as PEM. To be used by clients
        /// that replace their trust store (SSL_CERT_FILE, ...)
        /// </summary>
        public string? CaBundlePath { get; init; }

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
        private readonly ExportedCertificateAuthority _certificateAuthority;

        private ReadyFile(string path, ExportedCertificateAuthority certificateAuthority)
        {
            _path = path;
            _certificateAuthority = certificateAuthority;
        }

        public static ReadyFile Write(
            FileInfo readyFile, string instanceIdentifier,
            IEnumerable<IPEndPoint> endPoints, FluxzySetting setting, FileInfo? outputFile)
        {
            var certificateAuthority = ExportedCertificateAuthority.Create(setting, instanceIdentifier);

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
                CaCertificatePath = certificateAuthority.CertificatePath,
                CaBundlePath = certificateAuthority.BundlePath,
                StartedAt = DateTime.UtcNow
            };

            readyFile.Directory?.Create();

            // A stop request left by a previous session must not end this one
            ExportedCertificateAuthority.TryDelete(SessionStopConditions.GetStopFilePath(readyFile.FullName));

            // Write then move, a reader never sees a partial file
            var temporaryPath = readyFile.FullName + ".tmp";

            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(content, ReadyFileContent.JsonOptions));
            File.Move(temporaryPath, readyFile.FullName, true);

            return new ReadyFile(readyFile.FullName, certificateAuthority);
        }

        public void Dispose()
        {
            ExportedCertificateAuthority.TryDelete(_path);
            _certificateAuthority.Dispose();
        }
    }
}
