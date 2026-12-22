// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

namespace Fluxzy.Utils.ProcessTracking
{
    /// <summary>
    /// Provides functionality to retrieve process information from a local port number.
    /// </summary>
    public interface IProcessTracker
    {
        /// <summary>
        /// Retrieves process information for the process bound to the specified local port.
        /// </summary>
        /// <param name="localPort">The local port number to look up.</param>
        /// <returns>Process information if found; otherwise, null.</returns>
        ProcessInfo? GetProcessInfo(int localPort);

        /// <summary>
        /// Retrieves process information for the process that owns the connection between the specified ports.
        /// Several processes can share a local port when they connect to different destinations.
        /// </summary>
        /// <param name="localPort">The local port of the connection, seen from the process to look up.</param>
        /// <param name="remotePort">The remote port of the connection, seen from the process to look up.</param>
        /// <returns>Process information if found; otherwise, null.</returns>
        ProcessInfo? GetProcessInfo(int localPort, int remotePort) => GetProcessInfo(localPort);
    }
}
