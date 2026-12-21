// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using Fluxzy.Clients.H2.Frames;

namespace Fluxzy.Clients.H2
{
    /// <summary>
    ///     What fluxzy announces to a remote in place of the HTTP/2 fingerprint of a client, for
    ///     one <see cref="FingerprintMirrorPolicy" />.
    ///     The values of the client are announced as they are: a window that is made smaller
    ///     is another fingerprint. Two things are the exception, because fluxzy cannot honour
    ///     them: server push, which it does not handle, and frames larger than what it accepts
    ///     to hold. With <see cref="FingerprintMirrorPolicy.BestEffort" /> they are changed, and
    ///     the remote sees another fingerprint. With <see cref="FingerprintMirrorPolicy.Exact" />
    ///     they are announced, and the connection fails if the remote makes use of them.
    /// </summary>
    internal sealed class H2FingerprintMirror
    {
        private const ushort EnablePush = (ushort) SettingIdentifier.SettingsEnablePush;
        private const ushort MaxFrameSize = (ushort) SettingIdentifier.SettingsMaxFrameSize;

        private H2FingerprintMirror(
            H2Fingerprint client, H2Fingerprint sent, IReadOnlyList<string> changes, IReadOnlyList<string> risks)
        {
            Client = client;
            Sent = sent;
            Changes = changes;
            Risks = risks;
        }

        /// <summary>
        ///     The fingerprint of the client.
        /// </summary>
        public H2Fingerprint Client { get; }

        /// <summary>
        ///     What is announced to the remote.
        /// </summary>
        public H2Fingerprint Sent { get; }

        /// <summary>
        ///     What <see cref="Sent" /> changes of <see cref="Client" />. Empty when the remote
        ///     sees the fingerprint of the client.
        /// </summary>
        public IReadOnlyList<string> Changes { get; }

        /// <summary>
        ///     What <see cref="Sent" /> announces that fluxzy cannot honour.
        /// </summary>
        public IReadOnlyList<string> Risks { get; }

        public bool IsExact => Changes.Count == 0;

        /// <param name="client"></param>
        /// <param name="policy"></param>
        /// <param name="maxFrameSizeAllowed">The largest frame fluxzy accepts from a remote</param>
        public static H2FingerprintMirror Create(
            H2Fingerprint client, FingerprintMirrorPolicy policy,
            int maxFrameSizeAllowed = H2StreamSetting.DefaultMaxFrameSizeAllowed)
        {
            var exact = policy == FingerprintMirrorPolicy.Exact;
            var settings = new List<H2SettingValue>(client.Settings.Count + 1);
            var changes = new List<string>();
            var risks = new List<string>();
            var pushIsSet = false;

            foreach (var setting in client.Settings) {
                var sent = setting;

                if (setting.Identifier == EnablePush) {
                    pushIsSet = true;

                    if (setting.Value != 0) {
                        if (exact) {
                            risks.Add($"SETTINGS_ENABLE_PUSH is announced with {setting.Value}, " +
                                      "and fluxzy does not handle a response pushed by the remote.");
                        }
                        else {
                            sent = new H2SettingValue(EnablePush, 0);

                            changes.Add($"SETTINGS_ENABLE_PUSH is announced with 0 instead of {setting.Value}: " +
                                        "fluxzy does not handle a response pushed by the remote.");
                        }
                    }
                }

                if (setting.Identifier == MaxFrameSize && setting.Value > (uint) maxFrameSizeAllowed) {
                    if (exact) {
                        risks.Add($"SETTINGS_MAX_FRAME_SIZE is announced with {setting.Value}, " +
                                  $"and fluxzy does not read a frame larger than {maxFrameSizeAllowed}.");
                    }
                    else {
                        sent = new H2SettingValue(MaxFrameSize, (uint) maxFrameSizeAllowed);

                        changes.Add($"SETTINGS_MAX_FRAME_SIZE is announced with {maxFrameSizeAllowed} " +
                                    $"instead of {setting.Value}: fluxzy does not read a larger frame.");
                    }
                }

                settings.Add(sent);
            }

            // A client that says nothing about push leaves it enabled.
            if (!pushIsSet) {
                if (exact || settings.Count == H2Fingerprint.MaxEntryCount) {
                    risks.Add("SETTINGS_ENABLE_PUSH is not announced, which leaves server push enabled, " +
                              "and fluxzy does not handle a response pushed by the remote.");
                }
                else {
                    var position = settings.FindIndex(s => s.Identifier > EnablePush);

                    settings.Insert(position < 0 ? settings.Count : position, new H2SettingValue(EnablePush, 0));

                    changes.Add("SETTINGS_ENABLE_PUSH is announced with 0 while the client does not announce it: " +
                                "fluxzy does not handle a response pushed by the remote.");
                }
            }

            var result = changes.Count == 0
                ? client
                : new H2Fingerprint(
                    settings, client.ConnectionWindowIncrement, client.PseudoHeaderOrder, client.Priorities,
                    client.HeadersPriority, client.FirstStreamIdentifier);

            return new H2FingerprintMirror(client, result, changes, risks);
        }

        /// <summary>
        ///     Says how what is sent differs from the fingerprint of the client. Empty when it
        ///     does not.
        /// </summary>
        public string DescribeGap()
        {
            return Changes.Count == 0
                ? string.Empty
                : $"The HTTP/2 fingerprint of the client ({Client.AkamaiText}) cannot be sent upstream as it is. " +
                  string.Join(" ", Changes);
        }

        /// <summary>
        ///     Says what is announced as the client did while fluxzy cannot honour it. Empty when
        ///     there is nothing of the kind.
        /// </summary>
        public string DescribeRisk()
        {
            return Risks.Count == 0
                ? string.Empty
                : $"The HTTP/2 fingerprint of the client ({Client.AkamaiText}) is sent upstream as it is. " +
                  string.Join(" ", Risks) + " The connection fails if the remote makes use of it.";
        }
    }
}
