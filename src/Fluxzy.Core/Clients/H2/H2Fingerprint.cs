// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Fluxzy.Clients.H2.Frames;

namespace Fluxzy.Clients.H2
{
    /// <summary>
    ///     What an HTTP/2 client shows of itself when it opens a connection and sends its first
    ///     request: the SETTINGS frame, the connection WINDOW_UPDATE, the PRIORITY frames, the
    ///     order of the pseudo-headers, the priority carried by HEADERS and the identifier of
    ///     the first stream.
    ///     The first four are the parts of the fingerprint text introduced by Akamai, as in
    ///     <c>1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p</c>. The last two are not in
    ///     that text but differ between clients and are visible to the remote.
    ///     Instances do not change once made and compare by value: the same instance can be
    ///     given to any number of exchanges and connections.
    /// </summary>
    public sealed class H2Fingerprint : IEquatable<H2Fingerprint>
    {
        /// <summary>
        ///     The largest number of settings, and of PRIORITY frames, a fingerprint holds.
        /// </summary>
        public const int MaxEntryCount = 64;

        private const int DefaultWindowSize = 65535;
        private const int DefaultMaxFrameSize = 16384;

        private readonly H2SettingValue[] _settings;
        private readonly H2PriorityValue[] _priorities;
        private readonly int _hashCode;

        private H2FingerprintMirror? _bestEffortMirror;
        private H2FingerprintMirror? _exactMirror;

        /// <param name="settings">The content of the SETTINGS frame, in the order sent</param>
        /// <param name="connectionWindowIncrement">
        ///     The increment of the WINDOW_UPDATE sent on the connection after the settings,
        ///     0 when none is sent
        /// </param>
        /// <param name="pseudoHeaderOrder">The order of the pseudo-headers of a request</param>
        /// <param name="priorities">The PRIORITY frames sent before the first request</param>
        /// <param name="headersPriority">The priority carried by the HEADERS frame of a request, if any</param>
        /// <param name="firstStreamIdentifier">The stream of the first request</param>
        public H2Fingerprint(
            IEnumerable<H2SettingValue> settings,
            uint connectionWindowIncrement = 0,
            H2PseudoHeaderOrder pseudoHeaderOrder = default,
            IEnumerable<H2PriorityValue>? priorities = null,
            H2StreamPriority? headersPriority = null,
            int firstStreamIdentifier = 1)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));

            _settings = ToArray(settings, nameof(settings));
            _priorities = priorities == null ? Array.Empty<H2PriorityValue>() : ToArray(priorities, nameof(priorities));

            if (connectionWindowIncrement > int.MaxValue) {
                throw new ArgumentOutOfRangeException(nameof(connectionWindowIncrement),
                    "A window increment is a 31-bit value");
            }

            if (firstStreamIdentifier < 1 || firstStreamIdentifier % 2 == 0) {
                throw new ArgumentOutOfRangeException(nameof(firstStreamIdentifier),
                    "A client opens streams with odd identifiers");
            }

            ConnectionWindowIncrement = connectionWindowIncrement;
            PseudoHeaderOrder = pseudoHeaderOrder;
            HeadersPriority = headersPriority;
            FirstStreamIdentifier = firstStreamIdentifier;

            StreamWindowSize = DefaultWindowSize;
            MaxFrameSize = DefaultMaxFrameSize;

            foreach (var setting in _settings) {
                // A setting sent twice takes its last value (RFC 9113, 6.5.3).
                var value = (int) Math.Min(setting.Value, int.MaxValue);

                switch ((SettingIdentifier) setting.Identifier) {
                    case SettingIdentifier.SettingsInitialWindowSize:
                        StreamWindowSize = value;
                        break;
                    case SettingIdentifier.SettingsMaxFrameSize:
                        MaxFrameSize = value;
                        break;
                    case SettingIdentifier.SettingsMaxHeaderListSize:
                        MaxHeaderListSize = value;
                        break;
                }
            }

            ConnectionWindowSize = (int) Math.Min((long) DefaultWindowSize + connectionWindowIncrement, int.MaxValue);
            AkamaiText = BuildAkamaiText(false);
            AkamaiTextWithoutGrease = Array.Exists(_settings, s => IsGreaseSetting(s.Identifier))
                ? BuildAkamaiText(true)
                : AkamaiText;
            _hashCode = BuildHashCode();
        }

        /// <summary>
        ///     What fluxzy sends when nothing else is asked.
        /// </summary>
        public static H2Fingerprint Default { get; } = new(
            new[] {
                new H2SettingValue(SettingIdentifier.SettingsHeaderTableSize, 65536),
                new H2SettingValue(SettingIdentifier.SettingsEnablePush, 0),
                new H2SettingValue(SettingIdentifier.SettingsInitialWindowSize, 6291456),
                new H2SettingValue(SettingIdentifier.SettingsMaxHeaderListSize, 262144)
            },
            6291456 - DefaultWindowSize);

        /// <summary>
        ///     The content of the SETTINGS frame, in the order sent. An identifier unknown to
        ///     fluxzy is sent as it is.
        /// </summary>
        public IReadOnlyList<H2SettingValue> Settings => _settings;

        /// <summary>
        ///     The increment of the WINDOW_UPDATE sent on the connection after the settings,
        ///     0 when none is sent.
        /// </summary>
        public uint ConnectionWindowIncrement { get; }

        /// <summary>
        ///     The PRIORITY frames sent before the first request.
        /// </summary>
        public IReadOnlyList<H2PriorityValue> Priorities => _priorities;

        /// <summary>
        ///     The order of the pseudo-headers of a request.
        /// </summary>
        public H2PseudoHeaderOrder PseudoHeaderOrder { get; }

        /// <summary>
        ///     The priority carried by the HEADERS frame of a request, null when the frame has
        ///     none. Not part of <see cref="AkamaiText" />.
        /// </summary>
        public H2StreamPriority? HeadersPriority { get; }

        /// <summary>
        ///     The stream of the first request. Not part of <see cref="AkamaiText" />.
        /// </summary>
        public int FirstStreamIdentifier { get; }

        /// <summary>
        ///     The fingerprint in the form introduced by Akamai:
        ///     <c>SETTINGS|WINDOW_UPDATE|PRIORITY|pseudo-header order</c>.
        /// </summary>
        public string AkamaiText { get; }

        /// <summary>
        ///     <see cref="AkamaiText" /> without the settings that <see cref="IsGreaseSetting" />
        ///     tells apart: what is left is the same on every connection of the client.
        /// </summary>
        internal string AkamaiTextWithoutGrease { get; }

        /// <summary>
        ///     The window of a stream as the peer sees it: SETTINGS_INITIAL_WINDOW_SIZE, or the
        ///     protocol default when it is not sent.
        /// </summary>
        internal int StreamWindowSize { get; }

        /// <summary>
        ///     The window of the connection as the peer sees it.
        /// </summary>
        internal int ConnectionWindowSize { get; }

        /// <summary>
        ///     The largest frame the peer is told it can send: SETTINGS_MAX_FRAME_SIZE, or the
        ///     protocol default when it is not sent.
        /// </summary>
        internal int MaxFrameSize { get; }

        /// <summary>
        ///     SETTINGS_MAX_HEADER_LIST_SIZE, null when it is not sent.
        /// </summary>
        internal int? MaxHeaderListSize { get; }

        /// <summary>
        ///     True for the identifier of a setting that means nothing, sent to keep servers
        ///     tolerant of the settings they do not know (GREASE). Chromium has sent one, with an
        ///     identifier of the form 0x?a?a and a value both drawn for each connection.
        /// </summary>
        internal static bool IsGreaseSetting(ushort identifier)
        {
            return (identifier & 0x0f0f) == 0x0a0a;
        }

        /// <summary>
        ///     What is announced to a remote in place of this fingerprint, made once per policy.
        /// </summary>
        internal H2FingerprintMirror GetMirror(FingerprintMirrorPolicy policy)
        {
            // Two threads may each make one: they are the same, and one of them is kept.
            return policy == FingerprintMirrorPolicy.Exact
                ? _exactMirror ??= H2FingerprintMirror.Create(this, FingerprintMirrorPolicy.Exact)
                : _bestEffortMirror ??= H2FingerprintMirror.Create(this, FingerprintMirrorPolicy.BestEffort);
        }

        public bool Equals(H2Fingerprint? other)
        {
            if (ReferenceEquals(this, other))
                return true;

            if (other is null || _hashCode != other._hashCode)
                return false;

            return ConnectionWindowIncrement == other.ConnectionWindowIncrement
                   && PseudoHeaderOrder.Equals(other.PseudoHeaderOrder)
                   && FirstStreamIdentifier == other.FirstStreamIdentifier
                   && Nullable.Equals(HeadersPriority, other.HeadersPriority)
                   && _settings.AsSpan().SequenceEqual(other._settings)
                   && _priorities.AsSpan().SequenceEqual(other._priorities);
        }

        /// <summary>
        ///     Reads the text form introduced by Akamai, as in
        ///     <c>1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p</c>. What that text does
        ///     not hold is given aside.
        /// </summary>
        /// <exception cref="FormatException">The text is not a fingerprint</exception>
        public static H2Fingerprint Parse(
            string akamaiText, H2StreamPriority? headersPriority = null, int firstStreamIdentifier = 1)
        {
            if (akamaiText == null)
                throw new ArgumentNullException(nameof(akamaiText));

            if (!TryParse(akamaiText, out var result, headersPriority, firstStreamIdentifier))
                throw new FormatException($"'{akamaiText}' is not an HTTP/2 fingerprint");

            return result;
        }

        public static bool TryParse(
            string? akamaiText, out H2Fingerprint result,
            H2StreamPriority? headersPriority = null, int firstStreamIdentifier = 1)
        {
            result = null!;

            if (akamaiText == null)
                return false;

            var parts = akamaiText.Trim().Split('|');

            if (parts.Length != 4
                || !TryParseSettings(parts[0], out var settings)
                || !uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var increment)
                || increment > int.MaxValue
                || !TryParsePriorities(parts[2], out var priorities)
                || !H2PseudoHeaderOrder.TryParse(parts[3], out var order)
                || firstStreamIdentifier < 1 || firstStreamIdentifier % 2 == 0)
                return false;

            result = new H2Fingerprint(settings, increment, order, priorities, headersPriority, firstStreamIdentifier);

            return true;
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as H2Fingerprint);
        }

        public override int GetHashCode()
        {
            return _hashCode;
        }

        public override string ToString()
        {
            return AkamaiText;
        }

        private static T[] ToArray<T>(IEnumerable<T> items, string name)
        {
            var result = new List<T>(items).ToArray();

            if (result.Length > MaxEntryCount)
                throw new ArgumentException($"A fingerprint holds at most {MaxEntryCount} entries", name);

            return result;
        }

        private static bool TryParseSettings(string text, out List<H2SettingValue> settings)
        {
            settings = new List<H2SettingValue>();

            if (text.Length == 0)
                return true;

            // Both separators are found in the wild.
            foreach (var item in text.Split(';', ',')) {
                var pair = item.Split(':');

                if (pair.Length != 2
                    || !ushort.TryParse(pair[0], NumberStyles.None, CultureInfo.InvariantCulture, out var identifier)
                    || !uint.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                    || settings.Count == MaxEntryCount)
                    return false;

                settings.Add(new H2SettingValue(identifier, value));
            }

            return true;
        }

        private static bool TryParsePriorities(string text, out List<H2PriorityValue> priorities)
        {
            priorities = new List<H2PriorityValue>();

            if (text.Length == 0 || text == "0")
                return true;

            foreach (var item in text.Split(',')) {
                var fields = item.Split(':');

                if (fields.Length != 4
                    || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var stream)
                    || (fields[1] != "0" && fields[1] != "1")
                    || !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var dependency)
                    || !int.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out var weight)
                    || stream < 1
                    || weight < H2StreamPriority.MinWeight || weight > H2StreamPriority.MaxWeight
                    || priorities.Count == MaxEntryCount)
                    return false;

                priorities.Add(new H2PriorityValue(stream, new H2StreamPriority(weight, dependency, fields[1] == "1")));
            }

            return true;
        }

        private string BuildAkamaiText(bool withoutGrease)
        {
            var builder = new StringBuilder(64);

            foreach (var setting in _settings) {
                if (withoutGrease && IsGreaseSetting(setting.Identifier))
                    continue;

                if (builder.Length > 0)
                    builder.Append(';');

                builder.Append(setting.Identifier.ToString(CultureInfo.InvariantCulture))
                       .Append(':')
                       .Append(setting.Value.ToString(CultureInfo.InvariantCulture));
            }

            builder.Append('|').Append(ConnectionWindowIncrement.ToString(CultureInfo.InvariantCulture)).Append('|');

            if (_priorities.Length == 0)
                builder.Append('0');

            for (var i = 0; i < _priorities.Length; i++) {
                if (i > 0)
                    builder.Append(',');

                var priority = _priorities[i];

                builder.Append(priority.StreamIdentifier.ToString(CultureInfo.InvariantCulture))
                       .Append(':')
                       .Append(priority.Priority.Exclusive ? '1' : '0')
                       .Append(':')
                       .Append(priority.Priority.StreamDependency.ToString(CultureInfo.InvariantCulture))
                       .Append(':')
                       .Append(priority.Priority.Weight.ToString(CultureInfo.InvariantCulture));
            }

            builder.Append('|').Append(PseudoHeaderOrder.ToString());

            return builder.ToString();
        }

        private int BuildHashCode()
        {
            var hashCode = new HashCode();

            foreach (var setting in _settings) {
                hashCode.Add(setting);
            }

            foreach (var priority in _priorities) {
                hashCode.Add(priority);
            }

            hashCode.Add(ConnectionWindowIncrement);
            hashCode.Add(PseudoHeaderOrder);
            hashCode.Add(HeadersPriority);
            hashCode.Add(FirstStreamIdentifier);

            return hashCode.ToHashCode();
        }
    }

    /// <summary>
    ///     One entry of a SETTINGS frame.
    /// </summary>
    public readonly struct H2SettingValue : IEquatable<H2SettingValue>
    {
        public H2SettingValue(ushort identifier, uint value)
        {
            Identifier = identifier;
            Value = value;
        }

        public H2SettingValue(SettingIdentifier identifier, uint value)
            : this((ushort) identifier, value)
        {
        }

        public ushort Identifier { get; }

        public uint Value { get; }

        public bool Equals(H2SettingValue other)
        {
            return Identifier == other.Identifier && Value == other.Value;
        }

        public override bool Equals(object? obj)
        {
            return obj is H2SettingValue other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Identifier, Value);
        }

        public override string ToString()
        {
            return $"{Identifier}:{Value}";
        }
    }

    /// <summary>
    ///     The priority of a stream as HTTP/2 first defined it (RFC 7540, 5.3), carried by a
    ///     PRIORITY frame or by a HEADERS frame.
    /// </summary>
    public readonly struct H2StreamPriority : IEquatable<H2StreamPriority>
    {
        public const int MinWeight = 1;
        public const int MaxWeight = 256;

        /// <param name="weight">From 1 to 256. The frame holds this value minus one.</param>
        /// <param name="streamDependency">The stream this one depends on, 0 for none</param>
        /// <param name="exclusive">Whether the dependency is exclusive</param>
        public H2StreamPriority(int weight, int streamDependency = 0, bool exclusive = false)
        {
            if (weight < MinWeight || weight > MaxWeight)
                throw new ArgumentOutOfRangeException(nameof(weight), "A weight goes from 1 to 256");

            if (streamDependency < 0)
                throw new ArgumentOutOfRangeException(nameof(streamDependency));

            Weight = weight;
            StreamDependency = streamDependency;
            Exclusive = exclusive;
        }

        public int Weight { get; }

        public int StreamDependency { get; }

        public bool Exclusive { get; }

        public bool Equals(H2StreamPriority other)
        {
            return Weight == other.Weight
                   && StreamDependency == other.StreamDependency
                   && Exclusive == other.Exclusive;
        }

        public override bool Equals(object? obj)
        {
            return obj is H2StreamPriority other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Weight, StreamDependency, Exclusive);
        }
    }

    /// <summary>
    ///     A PRIORITY frame: a stream and the priority it is given.
    /// </summary>
    public readonly struct H2PriorityValue : IEquatable<H2PriorityValue>
    {
        public H2PriorityValue(int streamIdentifier, H2StreamPriority priority)
        {
            if (streamIdentifier < 1)
                throw new ArgumentOutOfRangeException(nameof(streamIdentifier));

            StreamIdentifier = streamIdentifier;
            Priority = priority;
        }

        public int StreamIdentifier { get; }

        public H2StreamPriority Priority { get; }

        public bool Equals(H2PriorityValue other)
        {
            return StreamIdentifier == other.StreamIdentifier && Priority.Equals(other.Priority);
        }

        public override bool Equals(object? obj)
        {
            return obj is H2PriorityValue other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(StreamIdentifier, Priority);
        }
    }

    public enum H2PseudoHeader : byte
    {
        Method = 0,
        Scheme = 1,
        Path = 2,
        Authority = 3
    }

    /// <summary>
    ///     The order in which a client sends the four pseudo-headers of a request. The default
    ///     value is the order of fluxzy: method, scheme, path, authority.
    /// </summary>
    public readonly struct H2PseudoHeaderOrder : IEquatable<H2PseudoHeaderOrder>
    {
        private const string Letters = "mspa";

        // Two bits per position, each holding the pseudo-header xor the position, so that the
        // default value of the struct is a valid order.
        private readonly byte _code;

        public H2PseudoHeaderOrder(
            H2PseudoHeader first, H2PseudoHeader second, H2PseudoHeader third, H2PseudoHeader fourth)
        {
            var seen = 0;
            var code = 0;

            Span<H2PseudoHeader> headers = stackalloc[] { first, second, third, fourth };

            for (var position = 0; position < 4; position++) {
                var header = (int) headers[position];

                if (header > 3)
                    throw new ArgumentOutOfRangeException(nameof(first), "Unknown pseudo-header");

                seen |= 1 << header;
                code |= (header ^ position) << (position * 2);
            }

            if (seen != 0b1111)
                throw new ArgumentException("Each pseudo-header must be present once");

            _code = (byte) code;
        }

        /// <summary>
        ///     The pseudo-header sent at a position, from 0 to 3.
        /// </summary>
        public H2PseudoHeader this[int position] {
            get
            {
                if (position < 0 || position > 3)
                    throw new ArgumentOutOfRangeException(nameof(position));

                return (H2PseudoHeader) (((_code >> (position * 2)) & 0b11) ^ position);
            }
        }

        /// <summary>
        ///     Reads an order written with the initials of the pseudo-headers, as in
        ///     <c>m,a,s,p</c>.
        /// </summary>
        public static H2PseudoHeaderOrder Parse(string text)
        {
            if (text == null)
                throw new ArgumentNullException(nameof(text));

            if (!TryParse(text, out var result))
                throw new FormatException($"'{text}' is not an order of pseudo-headers");

            return result;
        }

        public static bool TryParse(string? text, out H2PseudoHeaderOrder result)
        {
            result = default;

            if (text == null)
                return false;

            Span<H2PseudoHeader> headers = stackalloc H2PseudoHeader[4];
            var count = 0;
            var seen = 0;

            foreach (var character in text) {
                if (character == ',' || character == ' ')
                    continue;

                var header = Letters.IndexOf(char.ToLowerInvariant(character));

                if (header < 0 || count == 4 || (seen & (1 << header)) != 0)
                    return false;

                seen |= 1 << header;
                headers[count++] = (H2PseudoHeader) header;
            }

            if (count != 4)
                return false;

            result = new H2PseudoHeaderOrder(headers[0], headers[1], headers[2], headers[3]);

            return true;
        }

        public bool Equals(H2PseudoHeaderOrder other)
        {
            return _code == other._code;
        }

        public override bool Equals(object? obj)
        {
            return obj is H2PseudoHeaderOrder other && Equals(other);
        }

        public override int GetHashCode()
        {
            return _code;
        }

        public override string ToString()
        {
            return string.Create(7, this, static (span, order) => {
                for (var position = 0; position < 4; position++) {
                    if (position > 0)
                        span[position * 2 - 1] = ',';

                    span[position * 2] = Letters[(int) order[position]];
                }
            });
        }
    }
}
