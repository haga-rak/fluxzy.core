// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.IO;
using System.Threading.Tasks;
using Fluxzy.Clients.H2.Frames;

namespace Fluxzy.Clients.H2
{
    internal static class SettingHelper
    {
        private const int FrameHeaderLength = 9;
        private const int SettingLength = 6;
        private const int WindowUpdateFrameLength = FrameHeaderLength + 4;
        private const int PriorityFrameLength = FrameHeaderLength + 5;

        private static int WriteStartupSetting(Span<byte> buffer, H2Fingerprint fingerprint)
        {
            var settings = fingerprint.Settings;
            var written = SettingFrame.WriteMultipleHeader(buffer, settings.Count);

            for (var i = 0; i < settings.Count; i++) {
                written += SettingFrame.WriteMultipleBody(
                    buffer.Slice(written), settings[i].Identifier, settings[i].Value);
            }

            return written;
        }

        /// <summary>
        ///     Writes what a client sends when the connection opens, in the order clients send
        ///     it: the preface, SETTINGS, the connection WINDOW_UPDATE, the PRIORITY frames.
        /// </summary>
        internal static int WriteWelcome(ReadOnlySpan<byte> preface, Span<byte> buffer, H2Fingerprint fingerprint)
        {
            preface.CopyTo(buffer);

            var written = preface.Length;

            written += WriteStartupSetting(buffer.Slice(written), fingerprint);

            if (fingerprint.ConnectionWindowIncrement != 0) {
                written += new WindowUpdateFrame((int) fingerprint.ConnectionWindowIncrement, 0)
                    .Write(buffer.Slice(written));
            }

            var priorities = fingerprint.Priorities;

            for (var i = 0; i < priorities.Count; i++) {
                var priority = priorities[i].Priority;

                written += new PriorityFrame(
                        priorities[i].StreamIdentifier, priority.Exclusive, priority.StreamDependency,
                        (byte) (priority.Weight - 1))
                    .Write(buffer.Slice(written));
            }

            return written;
        }

        internal static int GetWelcomeLength(int prefaceLength, H2Fingerprint fingerprint)
        {
            return prefaceLength
                   + FrameHeaderLength + fingerprint.Settings.Count * SettingLength
                   + WindowUpdateFrameLength
                   + fingerprint.Priorities.Count * PriorityFrameLength;
        }

        public static void WriteWelcomeSettings(byte [] preface, Stream innerStream, H2Fingerprint fingerprint)
        {
            var length = GetWelcomeLength(preface.Length, fingerprint);

            Span<byte> welcomeBuffer = length <= 512 ? stackalloc byte[512] : new byte[length];

            var written = WriteWelcome(preface, welcomeBuffer, fingerprint);

            innerStream.Write(welcomeBuffer[..written]);
        }

        public static async Task WriteAckSetting(Stream innerStream)
        {
            var settingBuffer = ArrayPool<byte>.Shared.Rent(80);

            try {
                var written = new SettingFrame(true).Write(settingBuffer);
                await innerStream.WriteAsync(settingBuffer, 0, written).ConfigureAwait(false);
            }
            finally {
                ArrayPool<byte>.Shared.Return(settingBuffer);
            }
        }

        public static void WriteAck(Stream innerStream)
        {
            Span<byte> settingBuffer = stackalloc byte[80];
            var settingFrame = new SettingFrame(true);
            var written = settingFrame.Write(settingBuffer);

            innerStream.Write(settingBuffer.Slice(0, written));
        }
    }
}
