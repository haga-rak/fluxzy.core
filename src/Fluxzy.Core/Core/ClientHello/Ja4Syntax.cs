// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     The shape of a JA4 fingerprint: "t13d1516h2_8daaf6152771_02713d6af862".
    /// </summary>
    internal static class Ja4Syntax
    {
        // Transport, version, SNI flag, cipher count, extension count, ALPN.
        private const int HeaderLength = 10;

        private const int HashLength = 12;

        public const int Length = HeaderLength + 1 + HashLength + 1 + HashLength;

        /// <summary>
        ///     True for a whole JA4 fingerprint written in lower case.
        /// </summary>
        public static bool IsValid(ReadOnlySpan<char> value)
        {
            if (value.Length != Length)
                return false;

            if (value[0] != 't' && value[0] != 'q' && value[0] != 'd')
                return false;

            // "13", "12" ... and "s3", "s2", "d1", "d2", "d3", "00"
            if (!IsLowerAlphaNumeric(value[1]) || !IsLowerAlphaNumeric(value[2]))
                return false;

            if (value[3] != 'd' && value[3] != 'i')
                return false;

            for (var i = 4; i < 8; i++) {
                if (!char.IsAsciiDigit(value[i]))
                    return false;
            }

            if (!IsLowerAlphaNumeric(value[8]) || !IsLowerAlphaNumeric(value[9]))
                return false;

            return value[HeaderLength] == '_'
                   && IsLowerHex(value.Slice(HeaderLength + 1, HashLength))
                   && value[HeaderLength + 1 + HashLength] == '_'
                   && IsLowerHex(value.Slice(HeaderLength + 2 + HashLength, HashLength));
        }

        private static bool IsLowerAlphaNumeric(char value)
        {
            return char.IsAsciiDigit(value) || char.IsAsciiLetterLower(value);
        }

        private static bool IsLowerHex(ReadOnlySpan<char> value)
        {
            foreach (var c in value) {
                if (!char.IsAsciiDigit(c) && (c < 'a' || c > 'f'))
                    return false;
            }

            return true;
        }
    }
}
