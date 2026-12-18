// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// What differs between the commands that run a capturing proxy
    /// </summary>
    internal class CaptureSessionOptions
    {
        /// <summary>
        /// Runs while the proxy is up, the session ends when it returns.
        /// When null, the session lasts until it is cancelled.
        /// </summary>
        public Func<CaptureSession, CancellationToken, Task>? Body { get; init; }

        /// <summary>
        /// Where the status messages go ("Listen on ...", "Packing output ...")
        /// </summary>
        public StatusOutput StatusOutput { get; init; } = StatusOutput.StandardOutput;
    }

    internal enum StatusOutput
    {
        StandardOutput,
        StandardError,
        None
    }

    internal sealed class NullStreamWriter : IStandardStreamWriter
    {
        public static NullStreamWriter Instance { get; } = new();

        public void Write(string? value)
        {
        }
    }

    /// <summary>
    /// A started proxy, handed to <see cref="CaptureSessionOptions.Body" />
    /// </summary>
    internal class CaptureSession
    {
        public CaptureSession(
            Proxy proxy, IReadOnlyCollection<IPEndPoint> endPoints, FluxzySetting setting,
            string instanceIdentifier, IStandardStreamWriter status, IStandardStreamWriter error,
            Func<string?> stopReason)
        {
            _stopReason = stopReason;
            Proxy = proxy;
            EndPoints = endPoints;
            Setting = setting;
            InstanceIdentifier = instanceIdentifier;
            Status = status;
            Error = error;
        }

        private readonly Func<string?> _stopReason;

        /// <summary>
        /// Set when a stop condition (timeout, idle timeout, stop request) ended the session
        /// </summary>
        public string? StopReason => _stopReason();

        public Proxy Proxy { get; }

        public IReadOnlyCollection<IPEndPoint> EndPoints { get; }

        public FluxzySetting Setting { get; }

        public string InstanceIdentifier { get; }

        public IStandardStreamWriter Status { get; }

        public IStandardStreamWriter Error { get; }
    }
}
