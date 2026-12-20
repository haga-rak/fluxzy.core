// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Frames;

namespace Fluxzy.Clients.Ssl
{
    /// <summary>
    /// Configuration holder for an impersonation profile.
    /// </summary>
    public class ImpersonateConfiguration
    {
        public ImpersonateConfiguration(
            ImpersonateNetworkSettings networkSettings,
            ImpersonateH2Setting h2Settings, List<ImpersonateHeader> headers)
        {
            Headers = headers;
            NetworkSettings = networkSettings;
            H2Settings = h2Settings;
        }

        /// <summary>
        /// Network settings.
        /// </summary>
        public ImpersonateNetworkSettings NetworkSettings { get; }

        /// <summary>
        /// HTTP/2 settings.
        /// </summary>
        public ImpersonateH2Setting H2Settings { get; }

        /// <summary>
        /// Header settings.
        /// </summary>
        public List<ImpersonateHeader> Headers { get; }
    }

    public class ImpersonateNetworkSettings
    {
        public ImpersonateNetworkSettings(string ja3FingerPrint, bool? greaseMode, 
            Dictionary<int, byte[]>? overrideClientExtensionsValues, int[]? signatureAlgorithms, int[]? earlySharedGroups)
        {
            Ja3FingerPrint = ja3FingerPrint;
            GreaseMode = greaseMode;
            OverrideClientExtensionsValues = overrideClientExtensionsValues;
            SignatureAlgorithms = signatureAlgorithms;
            EarlySharedGroups = earlySharedGroups;
        }

        /// <summary>
        /// JA3 fingerprint.
        /// </summary>
        public string Ja3FingerPrint { get; }

        /// <summary>
        /// When null, Grease mode will be inferred from the client extensions. 
        /// </summary>
        public bool? GreaseMode { get; }

        /// <summary>
        /// Override client extensions values.
        /// </summary>
        public Dictionary<int, byte[]>? OverrideClientExtensionsValues { get; }

        /// <summary>
        /// Signature algorithms. Order matters for JA4.
        /// </summary>
        public int[]? SignatureAlgorithms { get; }

        /// <summary>
        /// When using TLS v1.3, the named group on this list will be used for early shared key (key_share extensions).
        /// </summary>
        public int[]? EarlySharedGroups { get; }
    }

    /// <summary>
    ///  http2 announce settings.
    /// </summary>
    public class ImpersonateH2SettingItem
    {
        public ImpersonateH2SettingItem(SettingIdentifier identifier, int value)
        {
            Identifier = identifier;
            Value = value;
        }

        /// <summary>
        /// Setting identifier.
        /// </summary>
        public SettingIdentifier Identifier { get; }

        /// <summary>
        /// Setting value.
        /// </summary>
        public int Value { get; }
    }

    /// <summary>
    ///     The priority a HEADERS frame carries.
    /// </summary>
    public class ImpersonateH2Priority
    {
        public ImpersonateH2Priority(int weight, int streamDependency = 0, bool exclusive = false)
        {
            Weight = weight;
            StreamDependency = streamDependency;
            Exclusive = exclusive;
        }

        /// <summary>
        ///     From 1 to 256.
        /// </summary>
        public int Weight { get; }

        /// <summary>
        ///     The stream the request depends on, 0 for none.
        /// </summary>
        public int StreamDependency { get; }

        public bool Exclusive { get; }
    }

    /// <summary>
    ///     What the HTTP/2 connection of a profile sends when it opens and how its requests
    ///     are shaped.
    /// </summary>
    public class ImpersonateH2Setting
    {
        private const int DefaultWindowSize = 65535;

        public ImpersonateH2Setting(List<ImpersonateH2SettingItem> settings, bool removeDefaultValues)
        {
            Settings = settings;
            RemoveDefaultValues = removeDefaultValues;
        }

        /// <summary>
        ///     The content of the SETTINGS frame, sent in this order.
        /// </summary>
        public List<ImpersonateH2SettingItem> Settings { get; }

        /// <summary>
        ///     When false, <see cref="Settings" /> completes and overrides the settings fluxzy
        ///     sends by default instead of replacing them.
        /// </summary>
        public bool RemoveDefaultValues { get; }

        /// <summary>
        ///     The window of the connection, announced by the WINDOW_UPDATE that follows the
        ///     settings. It is not SETTINGS_INITIAL_WINDOW_SIZE, the window of a stream, which
        ///     is an item of <see cref="Settings" />. When null, the connection window is the
        ///     stream window.
        /// </summary>
        public int? InitialWindowSize { get; set; } = null;

        /// <summary>
        ///     The order of the pseudo-headers of a request, written with their initials as in
        ///     <c>m,a,s,p</c>. When null, the order of fluxzy: <c>m,s,p,a</c>.
        /// </summary>
        public string? PseudoHeaderOrder { get; set; }

        /// <summary>
        ///     The priority carried by the HEADERS frame of a request. When null, the frame
        ///     carries none.
        /// </summary>
        public ImpersonateH2Priority? HeadersPriority { get; set; }

        /// <summary>
        ///     The stream of the first request of a connection. When null, 1.
        /// </summary>
        public int? FirstStreamId { get; set; }

        /// <summary>
        ///     The fingerprint a connection made with this profile shows.
        /// </summary>
        /// <exception cref="ArgumentException">A value of the profile is not valid</exception>
        public H2Fingerprint ToH2Fingerprint()
        {
            var settings = new List<H2SettingValue>();

            if (!RemoveDefaultValues)
                settings.AddRange(H2Fingerprint.Default.Settings);

            foreach (var item in Settings) {
                var setting = new H2SettingValue((ushort) item.Identifier, (uint) Math.Max(0, item.Value));
                var existing = settings.FindIndex(s => s.Identifier == setting.Identifier);

                if (existing >= 0)
                    settings[existing] = setting;
                else
                    settings.Add(setting);
            }

            var connectionWindowSize = InitialWindowSize ?? GetStreamWindowSize();

            if (PseudoHeaderOrder == null || !H2PseudoHeaderOrder.TryParse(PseudoHeaderOrder, out var order)) {
                if (PseudoHeaderOrder != null) {
                    throw new ArgumentException(
                        $"'{PseudoHeaderOrder}' is not an order of pseudo-headers. Expected the four of m,a,s,p");
                }

                order = default;
            }

            return new H2Fingerprint(
                settings,
                (uint) Math.Max(0, connectionWindowSize - DefaultWindowSize),
                order,
                headersPriority: HeadersPriority == null
                    ? null
                    : new H2StreamPriority(
                        HeadersPriority.Weight, HeadersPriority.StreamDependency, HeadersPriority.Exclusive),
                firstStreamIdentifier: FirstStreamId ?? 1);
        }

        public H2StreamSetting ToH2StreamSetting()
        {
            return new H2StreamSetting {
                Fingerprint = ToH2Fingerprint()
            };
        }

        /// <summary>
        ///     The stream window the profile asks for, whether announced or not: what the
        ///     connection window was computed from before it had a value of its own.
        /// </summary>
        private int GetStreamWindowSize()
        {
            var result = PeerSetting.Default.WindowSize;

            foreach (var item in Settings) {
                if (item.Identifier == SettingIdentifier.SettingsInitialWindowSize)
                    result = item.Value;
            }

            return result;
        }
    }

    public class ImpersonateHeader
    {
        public ImpersonateHeader(string name, string value, bool skipIfExists = false)
        {
            Name = name;
            Value = value;
            SkipIfExists = skipIfExists;
        }

        public string Name { get; }

        public string Value { get; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool SkipIfExists { get; }
    }
}
