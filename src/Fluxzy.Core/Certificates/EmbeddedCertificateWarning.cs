// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.IO;
using System.Linq;
using System.Threading;
using Fluxzy.Core;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Microsoft.Extensions.Logging;

namespace Fluxzy.Certificates
{
    internal static class EmbeddedCertificateWarning
    {
        public const string DisableVariable = "FLUXZY_NO_DEFAULT_CA_WARNING";

        public const string Message =
            "WARNING: fluxzy is using its built-in root CA, whose private key is public. " +
            "Anyone can intercept the TLS traffic of a machine that trusts this certificate. " +
            "Use your own root CA instead (FluxzySetting.SetCaCertificate, the FLUXZY_ROOT_CERTIFICATE " +
            "environment variable or `fluxzy cert create`). " +
            "Set " + DisableVariable + "=1 to silence this warning.";

        public const string InstallMessage =
            "WARNING: the fluxzy built-in root CA is being installed as a trusted root on this machine. " +
            "Its private key is public: anyone can intercept the TLS traffic of this machine " +
            "for as long as this certificate stays trusted. " +
            "Use your own root CA instead (FluxzySetting.SetCaCertificate, the FLUXZY_ROOT_CERTIFICATE " +
            "environment variable or `fluxzy cert create`).";

        private static int _emitted;
        private static int _installEmitted;

        public static bool Decrypts(FluxzySetting setting)
        {
            return !setting.AlterationRules.Any(t => t.Action is SkipSslTunnelingAction && t.Filter is AnyFilter);
        }

        public static bool ShouldWarn(
            FluxzySetting setting, FluxzySecurity security, EnvironmentProvider environmentProvider)
        {
            return security.IsEmbedded
                   && setting.CaCertificate.RetrieveMode == CertificateRetrieveMode.FluxzyDefault
                   && !setting.GlobalSkipSslDecryption
                   && Decrypts(setting)
                   && !environmentProvider.EnvironmentVariableActive(DisableVariable);
        }

        public static void EmitOnce(ILogger? logger, TextWriter writer, bool installing)
        {
            if (Interlocked.Exchange(ref (installing ? ref _installEmitted : ref _emitted), 1) != 0) {
                return;
            }

            var message = installing ? InstallMessage : Message;

            logger?.LogWarning(message);
            writer.WriteLine(message);
        }
    }
}
