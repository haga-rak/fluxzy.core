// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.CommandLine;
using System.CommandLine.IO;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using System.Text.Json;
using Fluxzy.Certificates;
using Fluxzy.Cli.Commands.Dissects.Json;
using Fluxzy.Core;

namespace Fluxzy.Cli.Commands
{
    public class CertificateCommandBuilder
    {
        public Command Build(EnvironmentProvider environmentProvider)
        {
            var command = new Command("cert", "Manage root certificates used by the fluxzy");

            command.AddAlias("certificate");

            command.AddCommand(BuildExportCommand());
            command.AddCommand(BuildCheckCommand());
            command.AddCommand(BuildInstallCommand());
            command.AddCommand(BuildRemoveCommand());
            command.AddCommand(BuildListCommand());
            command.AddCommand(BuildCreateCommand());
            command.AddCommand(BuildDefaultCommand(environmentProvider));

            return command;
        }

        private static Option<bool> CreateJsonOption()
        {
            return new Option<bool>(new[] { "--json", "-j" }, () => false, "Output as JSON");
        }

        private static Command BuildExportCommand()
        {
            var exportCommand = new Command("export", "Export the default root CA used by fluxzy");

            var argumentFileInfo = new Argument<FileInfo>(
                "output-file",
                description: "The output file",
                parse: a => new FileInfo(a.Tokens.First().Value)) {
                Arity = ArgumentArity.ExactlyOne
            };

            exportCommand.AddArgument(argumentFileInfo);

            exportCommand.SetHandler(async fileInfo => {
                await using var stream = fileInfo.Create();
                var certificateManager = new DefaultCertificateAuthorityManager();

                certificateManager.DumpDefaultCertificate(stream);
            }, argumentFileInfo);

            return exportCommand;
        }

        private static Command BuildInstallCommand()
        {
            var exportCommand = new Command("install", "Trust a certificate as ROOT (need elevation)");

            var argumentFileInfo = new Argument<FileInfo?>(
                "cert-file",
                description: "A X509 certificate file or stdin if omitted",
                parse: argumentResult => {
                    if (!argumentResult.Tokens.Any()) {
                        return null;
                    }

                    return new FileInfo(argumentResult.Tokens.First().Value);
                }) {
                Arity = ArgumentArity.ZeroOrOne
            };

            exportCommand.AddArgument(argumentFileInfo);

            exportCommand.SetHandler(async fileInfo => {
                var certificateManager = new DefaultCertificateAuthorityManager();
                X509Certificate2 certificate;

                if (fileInfo == null) {
                    // READ stdin to end 

                    var inputStream = Console.OpenStandardInput();

                    // We read a certificate up to 8K 
                    var buffer = new byte[8 * 1024];
                    var memoryStream = new MemoryStream(buffer);
                    await inputStream.CopyToAsync(memoryStream);

                    certificate = new X509Certificate2(buffer.AsSpan().Slice(0, (int) memoryStream.Position));
                }
                else {
                    certificate = new X509Certificate2(await File.ReadAllBytesAsync(fileInfo.FullName));
                }

                var installed = await certificateManager.InstallCertificate(certificate);

                if (!installed) {
                    throw new Exception($"Failed to trust {certificate.SubjectName.Name}. The system trust store " +
                                        "was not updated (insufficient privileges or cancelled elevation).");
                }
            }, argumentFileInfo);

            return exportCommand;
        }

        private static Command BuildCheckCommand()
        {
            var exportCommand = new Command("check", "Check if the provided certificate (or the default root CA if omitted) is " +
                                                     "trusted");

            var argumentFileInfo = new Argument<FileInfo?>(
                "cert-file",
                description: "A X509 certificate file",
                parse: argument => new FileInfo(argument.Tokens.First().Value)) {
                Arity = ArgumentArity.ZeroOrOne
            };

            argumentFileInfo.SetDefaultValue("Default root CA");

            var jsonOption = CreateJsonOption();

            exportCommand.AddArgument(argumentFileInfo);
            exportCommand.AddOption(jsonOption);

            exportCommand.SetHandler(async context => {
                var fileInfo = context.ParseResult.GetValueForArgument(argumentFileInfo);
                var console = context.Console;

                var certificate = fileInfo != null ? 
                    new X509Certificate2(await File.ReadAllBytesAsync(fileInfo.FullName)) 
                    : FluxzySecurityParams.Current.BuiltinCertificate;

                var certificateManager = new DefaultCertificateAuthorityManager();
                var trusted = certificateManager.IsCertificateInstalled(certificate);

                if (context.ParseResult.GetValueForOption(jsonOption)) {
                    // The answer is on stdout in both cases, the exit code still tells it
                    console.Out.Write(JsonSerializer.Serialize(
                        CertificateJsonModel.Create(certificate, trusted), DissectJsonOptions.Indented) + "\n");

                    if (!trusted) {
                        context.ExitCode = 1;
                    }

                    return;
                }

                if (trusted){
                    console.WriteLine($"Trusted {certificate.SubjectName.Name}");
                }
                else {
                    throw new Exception($"NOT trusted {certificate.SubjectName.Name}");
                }
            });

            return exportCommand;
        }

        private static Command BuildRemoveCommand()
        {
            var exportCommand = new Command("uninstall", "Remove a certificate from Root CA authority store");

            var argumentFileInfo = new Argument<string>(
                "cert-thumbprint",
                description: "Certificate thumb print",
                parse: argument => argument.Tokens.First().Value) {
                Arity = ArgumentArity.ExactlyOne
            };

            exportCommand.AddArgument(argumentFileInfo);

            exportCommand.SetHandler(async (thumbPrint, console) => {
                var certificateManager = new DefaultCertificateAuthorityManager();
                await certificateManager.RemoveCertificate(thumbPrint);
            }, argumentFileInfo, new ConsoleBinder());

            return exportCommand;
        }

        private static Command BuildListCommand()
        {
            var exportCommand = new Command("list", "List all root certificates");

            var jsonOption = CreateJsonOption();

            exportCommand.AddOption(jsonOption);

            exportCommand.SetHandler((json, console) => {
                var certificateManager = new DefaultCertificateAuthorityManager();

                if (json) {
                    console.Out.Write(JsonSerializer.Serialize(
                        certificateManager.EnumerateRootCertificates().Select(c => new {
                            Thumbprint = c.ThumbPrint,
                            c.Subject
                        }), DissectJsonOptions.Indented) + "\n");

                    return Task.CompletedTask;
                }

                foreach (var certificate in certificateManager.EnumerateRootCertificates()) {
                    console.Out.WriteLine($"{certificate.ThumbPrint}\t{certificate.Subject}");
                }

                return Task.CompletedTask;
            }, jsonOption, new ConsoleBinder());

            return exportCommand;
        }

        private static Command BuildCreateCommand()
        {
            var createCommand = new Command("create", "Create a self-signed root CA certificate in PKCS#12 format");

            var argumentFileInfo = new Argument<string>(
                "filePath",
                description: "Output path of the certificate",
                parse: argument => argument.Tokens.First().Value) {
                Arity = ArgumentArity.ExactlyOne
            };

            var argumentCn = new Argument<string>(
                "common-name",
                description: "Common name of the certificate",
                parse: argument => argument.Tokens.First().Value) {
                Arity = ArgumentArity.ExactlyOne
            };

            var validityOption = new Option<int>(
                new[] { "--validity", "-v" },
                description: "Validity of the certificate in days from now",
                getDefaultValue: () => 365 * 10) {
                Arity = ArgumentArity.ExactlyOne
            };

            var keySizeOption = new Option<int>(
                new[] { "--key-size", "-k" },
                description: "RSA key size of the certificate. Valid values are multiple of 1024 (max 16384). " +
                             "Ignored when --key-algorithm is an ECDSA curve",
                parseArgument: r => {
                    var inputValueString = r.Tokens.FirstOrDefault()?.Value;

                    if (!int.TryParse(inputValueString, out var inputValue)) {
                        throw new ArgumentException(
                            $"Invalid key size {inputValueString}. Must be multiple of 1024 and less or equal than 16384.");
                    }

                    if (inputValue % 1024 != 0) {
                        throw new ArgumentException(
                            $"Invalid key size {inputValueString}. Must be multiple of 1024 and less or equal than 16384.");
                    }

                    if (inputValue > 16384 || inputValue < 1024) {
                        throw new ArgumentException(
                            $"Invalid key size {inputValueString}. Must be multiple of 1024 and less or equal than 16384.");
                    }

                    return inputValue;
                }) {
                Arity = ArgumentArity.ExactlyOne
            };

            var keyAlgorithmOption = new Option<CertificateKeyAlgorithm>(
                new[] { "--key-algorithm", "-a" },
                description: "Key algorithm of the certificate: rsa, ecdsa-p224, ecdsa-p256, ecdsa-p384 or ecdsa-p521",
                parseArgument: r => {
                    var rawValue = r.Tokens.FirstOrDefault()?.Value;

                    if (string.IsNullOrWhiteSpace(rawValue))
                        return CertificateKeyAlgorithm.Rsa;

                    // Accept hyphenated (ecdsa-p256), bare (p256) and enum-name (EcdsaP256) forms
                    switch (rawValue.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "")) {
                        case "rsa":
                            return CertificateKeyAlgorithm.Rsa;

                        case "ecdsap224":
                        case "p224":
                            return CertificateKeyAlgorithm.EcdsaP224;

                        case "ecdsap256":
                        case "p256":
                            return CertificateKeyAlgorithm.EcdsaP256;

                        case "ecdsap384":
                        case "p384":
                            return CertificateKeyAlgorithm.EcdsaP384;

                        case "ecdsap521":
                        case "p521":
                            return CertificateKeyAlgorithm.EcdsaP521;

                        default:
                            throw new ArgumentException(
                                $"Invalid key algorithm `{rawValue}`. Valid values are rsa, ecdsa-p224, " +
                                "ecdsa-p256, ecdsa-p384 and ecdsa-p521.");
                    }
                }) {
                Arity = ArgumentArity.ExactlyOne
            };

            // Build O, OU, L, ST, C options

            var passwordOption = new Option<string?>(
                new[] { "--password", "-p" },
                description: "Password for the created P12 file",
                getDefaultValue: () => null) {
                Arity = ArgumentArity.ExactlyOne
            };

            var oOption = new Option<string?>(
                new[] { "--O", "--o" },
                description: "Organization name",
                getDefaultValue: () => null) {
                Arity = ArgumentArity.ExactlyOne
            };

            var ouOption = new Option<string?>(
                new[] { "--OU", "--ou" },
                description: "Organization unit name",
                getDefaultValue: () => null) {
                Arity = ArgumentArity.ExactlyOne
            };

            var lOption = new Option<string?>(
                new[] { "--L", "--l" },
                description: "Locality name",
                getDefaultValue: () => null) {
                Arity = ArgumentArity.ExactlyOne
            };

            var stOption = new Option<string?>(
                new[] { "--ST", "--st" },
                description: "State or province name",
                getDefaultValue: () => null) {
                Arity = ArgumentArity.ExactlyOne
            };

            var cOption = new Option<string?>(
                new[] { "--C", "--c" },
                description: "Country name",
                getDefaultValue: () => null) {
                Arity = ArgumentArity.ExactlyOne
            };

            keySizeOption.SetDefaultValue(2048);
            keyAlgorithmOption.SetDefaultValue(CertificateKeyAlgorithm.Rsa);

            createCommand.AddArgument(argumentFileInfo);
            createCommand.AddArgument(argumentCn);
            createCommand.AddOption(validityOption);
            createCommand.AddOption(keySizeOption);
            createCommand.AddOption(keyAlgorithmOption);
            createCommand.AddOption(oOption);
            createCommand.AddOption(ouOption);
            createCommand.AddOption(lOption);
            createCommand.AddOption(stOption);
            createCommand.AddOption(cOption);
            createCommand.AddOption(passwordOption);

            createCommand.SetHandler(invocationContext => {
                var finalFileName =
                    invocationContext.ParseResult.GetValueForArgument(argumentFileInfo);

                var fileInfo = new FileInfo(finalFileName);

                var cCertificateBuilderOptions = new CertificateBuilderOptions(
                    invocationContext.ParseResult.GetValueForArgument(argumentCn)) {
                    Organization = invocationContext.Value<string>("O"),
                    OrganizationUnit = invocationContext.Value<string>("OU"),
                    Locality = invocationContext.Value<string>("L"),
                    State = invocationContext.Value<string>("ST"),
                    Country = invocationContext.Value<string>("C"),
                    DaysBeforeExpiration = invocationContext.Value<int>("validity"),
                    KeySize = invocationContext.Value<int>("key-size"),
                    KeyAlgorithm = invocationContext.Value<CertificateKeyAlgorithm>("key-algorithm"),
                    P12Password = invocationContext.Value<string>("password")
                };

                var certificateBuilder = new CertificateBuilder(cCertificateBuilderOptions);
                var result = certificateBuilder.CreateSelfSigned();

                fileInfo.Directory?.Create();
                File.WriteAllBytes(fileInfo.FullName, result);
            });

            return createCommand;
        }


        private static Command BuildDefaultCommand(EnvironmentProvider environmentProvider)
        {
            var setDefaultCommand = new Command("default",
                "Get or set the default root CA for the current user. A root CA unique to the user is created on first run. " +
                "Environment variable FLUXZY_ROOT_CERTIFICATE overrides this setting.");

            var argumentFileInfo = new Argument<string?>(
                "pkcs12-certificate",
                description: "",
                parse: argument => argument.Tokens.First().Value)
            {
                Arity = ArgumentArity.ZeroOrOne
            };

            var jsonOption = new Option<bool>(
                new[] { "--json", "-j" }, () => false,
                "Output the default root CA as JSON. No effect when a certificate is given to set it");

            setDefaultCommand.AddArgument(argumentFileInfo);
            setDefaultCommand.AddOption(jsonOption);

            setDefaultCommand.SetHandler(async (defaultCertificatePath, json, console) => {

                if (defaultCertificatePath == null) {
                    // Print default certificate 
                    var certificate = new FluxzySecurity(FluxzySecurity.DefaultCertificatePath, environmentProvider)
                        .BuiltinCertificate;

                    if (json) {
                        console.Out.Write(JsonSerializer.Serialize(
                            CertificateJsonModel.Create(certificate, null), DissectJsonOptions.Indented) + "\n");

                        return;
                    }

                    console.WriteLine(certificate.ToString(true));
                    return;
                }

                var certificateFileInfo = new FileInfo(defaultCertificatePath);

                if (!certificateFileInfo.Exists) {
                    throw new FileNotFoundException($"The certificate file does not exist " +
                                                    $"`{certificateFileInfo.FullName}`", certificateFileInfo.FullName);
                }

                var certificateContent = await File.ReadAllBytesAsync(certificateFileInfo.FullName);

                try
                {
                    using var newCertificate = new X509Certificate2(certificateContent);
                    var hasPk = newCertificate.HasPrivateKey;

                    if (!hasPk) {
                        throw new InvalidOperationException("The provided certificate must have a private key");
                    }
                }
                catch (CryptographicException tex) {
                    // We allow invalid password 
                    if (tex.HResult != -2146233087) {
                        throw new InvalidOperationException("The provided file is not a valid PKCS#12 certificate");
                    }
                    else {
                        console.WriteLine(@"Warning: The provided certificate has been added but needs a passphrase. " +
                                          @"Consider passing passphrase through" +
                                          @" FLUXZY_ROOT_CERTIFICATE_PASSWORD environment variable.");
                    }
                }

                console.WriteLine("The default certificate has been changed.");
                
                FluxzySecurity.SetDefaultCertificateForUser(
                    certificateContent, environmentProvider,
                    FluxzySecurity.DefaultCertificatePath);

            }, argumentFileInfo, jsonOption, new ConsoleBinder());

            return setDefaultCommand;
        }
    }

    internal class CertificateJsonModel
    {
        public string Subject { get; init; } = string.Empty;

        public string Issuer { get; init; } = string.Empty;

        public string Thumbprint { get; init; } = string.Empty;

        public string SerialNumber { get; init; } = string.Empty;

        public DateTime NotBefore { get; init; }

        public DateTime NotAfter { get; init; }

        public bool HasPrivateKey { get; init; }

        /// <summary>
        /// Whether the OS trusts it as a root, null when it was not checked
        /// </summary>
        public bool? Trusted { get; init; }

        public static CertificateJsonModel Create(X509Certificate2 certificate, bool? trusted)
        {
            return new CertificateJsonModel {
                Subject = certificate.Subject,
                Issuer = certificate.Issuer,
                Thumbprint = certificate.Thumbprint,
                SerialNumber = certificate.SerialNumber,
                NotBefore = certificate.NotBefore.ToUniversalTime(),
                NotAfter = certificate.NotAfter.ToUniversalTime(),
                HasPrivateKey = certificate.HasPrivateKey,
                Trusted = trusted
            };
        }
    }
}
