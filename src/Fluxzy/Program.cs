// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Certificates;
using Fluxzy.Cli.Commands;
using Fluxzy.Cli.Dockering;
using Fluxzy.Core;

namespace Fluxzy.Cli
{
    internal static class Program
    {
        internal static async Task<int> Main(string[] args)
        {
            var environmentProvider = new SystemEnvironmentProvider();

            if (ContainerEnvironmentHelper.IsInContainer(environmentProvider)) {
                args = ContainerEnvironmentHelper.CreateArgsFromEnvironment(args, environmentProvider);
            }

            if (Environment.GetEnvironmentVariable("appdata") == null) {
                Environment.SetEnvironmentVariable("appdata", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            }

            if (UserRootCertificate.AppliesTo(args)) {
                var createdPath = UserRootCertificate.EnsureCreated(
                    environmentProvider, FluxzySecurity.DefaultCertificatePath, Environment.MachineName);

                if (createdPath != null) {
                    Console.Error.WriteLine(
                        $"A root CA unique to this user has been created at {createdPath}. " +
                        "It replaces the fluxzy built-in root CA and is not trusted yet: " +
                        "run `fluxzy cert install` with the output of `fluxzy cert export`, or start with -i.");
                }
            }

            if (OperatingSystem.IsWindows()) {
                // What `fluxzy update` could not delete while the previous version was running
                Commands.Updates.StandaloneUpdater.CleanLeftovers(AppContext.BaseDirectory);
            }

            var silentConsole = environmentProvider.EnvironmentVariableActive("FLUXZY_NO_STDOUT");
            
            var outputConsole = silentConsole ? OutputConsole.CreateEmpty() : null ;

            var exitCode = await FluxzyStartup.Run(args, outputConsole, CancellationToken.None);

            return exitCode;
        }
    }
}
