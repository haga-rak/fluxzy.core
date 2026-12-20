// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using Fluxzy.Clients.H2.Frames;

namespace Fluxzy.Clients.H2
{
    public class H2StreamSetting
    {
        public PeerSetting Local { get; set; } = new() {
            WindowSize = 6291456, // 512Ko - 15663105 - 15 728 640
            SettingsMaxConcurrentStreams = 256
        };

        public PeerSetting Remote { get; set; } = new() {
            WindowSize = 65535 // HTTP/2 spec default (RFC 9113 §6.5.2)
        };

        public int SettingsHeaderTableSize { get; set; } = 65536;

        public int OverallWindowSize { get; set; } = 65535;

        internal const int DefaultMaxFrameSizeAllowed = 128 * 1024;

        public int MaxFrameSizeAllowed { get; set; } = DefaultMaxFrameSizeAllowed;

        public int MaxHeaderSize { get; set; } = 16384;

        /// <summary>
        ///     Number of idle seconds before the h2 connection is released
        /// </summary>
        public int MaxIdleSeconds { get; set; } = 500;

        /// <summary>
        ///     Assigned by the pool builder from the proxy runtime setting; not a user H2 knob.
        /// </summary>
        internal TimeSpan ResponseHeaderTimeout { get; set; } = TimeSpan.FromSeconds(100);

        internal TimeSpan ResponseBodyIdleTimeout { get; set; } = TimeSpan.Zero;

        /// <summary>
        ///     Downstream only. Number of stream resets (client RST_STREAM on an open stream,
        ///     refused streams, protocol-error resets) tolerated per <see cref="StreamResetWindow"/>
        ///     before the connection is closed with ENHANCE_YOUR_CALM (CVE-2023-44487).
        /// </summary>
        public int MaxStreamResetsPerWindow { get; set; } = 20;

        public TimeSpan StreamResetWindow { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        ///     Read buffer used by the connection. Should be at least MAX_FRAME_SIZE
        /// </summary>
        public int ReadBufferLength { get; set; } = 0x4000;

        /// <summary>
        /// 
        /// </summary>
        public TimeSpan WaitForSettingDelay { get; set; } = TimeSpan.FromSeconds(30);


        public HashSet<SettingIdentifier> AdvertiseSettings { get; set; } = new HashSet<SettingIdentifier>() {
            SettingIdentifier.SettingsHeaderTableSize,
            SettingIdentifier.SettingsEnablePush,
            SettingIdentifier.SettingsInitialWindowSize,
            SettingIdentifier.SettingsMaxHeaderListSize,
        };

        /// <summary>
        ///     What a connection to a remote sends when it opens, and how its requests are
        ///     shaped. When set, it replaces what <see cref="AdvertiseSettings" /> and
        ///     <see cref="Local" /> describe: these can only express known settings in
        ///     ascending order and a connection window equal to the stream window.
        /// </summary>
        public H2Fingerprint? Fingerprint { get; set; }

        /// <summary>
        ///     <see cref="Fingerprint" />, or the one <see cref="AdvertiseSettings" /> and
        ///     <see cref="Local" /> describe when none is set.
        /// </summary>
        internal H2Fingerprint ResolveFingerprint()
        {
            if (Fingerprint != null)
                return Fingerprint;

            var settings = new List<H2SettingValue>(6);

            foreach (var (identifier, value) in GetAnnouncementSettings()) {
                settings.Add(new H2SettingValue(identifier, (uint) Math.Max(0, value)));
            }

            return new H2Fingerprint(settings, (uint) Math.Max(0, Local.WindowSize - 65535));
        }

        public IEnumerable<(SettingIdentifier SettingIdentifier, int Value)> GetAnnouncementSettings()
        {
            if (AdvertiseSettings.Contains(SettingIdentifier.SettingsHeaderTableSize))
                yield return (SettingIdentifier.SettingsHeaderTableSize, SettingsHeaderTableSize);

            if (AdvertiseSettings.Contains(SettingIdentifier.SettingsEnablePush))
                yield return (SettingIdentifier.SettingsEnablePush, Local.EnablePush ? 1 : 0);

            if (AdvertiseSettings.Contains(SettingIdentifier.SettingsMaxConcurrentStreams))
                yield return (SettingIdentifier.SettingsMaxConcurrentStreams, Local.SettingsMaxConcurrentStreams);

            if (AdvertiseSettings.Contains(SettingIdentifier.SettingsInitialWindowSize))
                yield return (SettingIdentifier.SettingsInitialWindowSize, Local.WindowSize);

            if (AdvertiseSettings.Contains(SettingIdentifier.SettingsMaxFrameSize))
                yield return (SettingIdentifier.SettingsMaxFrameSize, Local.MaxFrameSize);

            if (AdvertiseSettings.Contains(SettingIdentifier.SettingsMaxHeaderListSize))
                yield return (SettingIdentifier.SettingsMaxHeaderListSize, Local.MaxHeaderListSize);
        }

        public void SetSetting(SettingIdentifier identifier, int value)
        {
            switch (identifier)
            {
                case SettingIdentifier.SettingsHeaderTableSize:
                    SettingsHeaderTableSize = value;
                    break;
                case SettingIdentifier.SettingsEnablePush:
                    Local.EnablePush = value == 1;
                    break;
                case SettingIdentifier.SettingsMaxConcurrentStreams:
                    Local.SettingsMaxConcurrentStreams = value;
                    break;
                case SettingIdentifier.SettingsInitialWindowSize:
                    Local.WindowSize = value;
                    break;
                case SettingIdentifier.SettingsMaxFrameSize:
                    Local.MaxFrameSize = value;
                    break;
                case SettingIdentifier.SettingsMaxHeaderListSize:
                    Local.MaxHeaderListSize = value;
                    break;
            }
        }
    }

    public class PeerSetting
    {
        public static PeerSetting Default { get; } = new();

        public int WindowSize { get; set; } = 6291456;

        public int MaxFrameSize { get; set; } = 0x4000;

        public bool EnablePush { get; set; } = false;

        public int MaxHeaderListSize { get; set; } = 262144;

        public int SettingsMaxConcurrentStreams { get; set; } = 100;

        public int MaxHeaderLine { get; set; } = 1024 * 16;
    }
}
