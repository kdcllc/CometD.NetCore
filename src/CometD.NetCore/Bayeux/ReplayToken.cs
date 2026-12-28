using System;
using System.Globalization;

using Newtonsoft.Json.Linq;

namespace CometD.NetCore.Bayeux
{
    /// <summary>
    /// An opaque replay ID. Numeric IDs go on the wire as JSON numbers, all others as strings.
    /// </summary>
    /// <remarks>
    /// <c>default(ReplayToken)</c> holds no ID: <see cref="IsNumeric"/> is <c>false</c>,
    /// <see cref="Value"/> and <see cref="ToString"/> are <c>null</c>, and
    /// <see cref="ToWireValue"/> throws <see cref="InvalidOperationException"/>.
    /// </remarks>
    public readonly struct ReplayToken : IEquatable<ReplayToken>
    {
        private readonly long _number;

        /// <summary>
        /// Initializes a new instance of the <see cref="ReplayToken"/> struct from a numeric ID.
        /// </summary>
        /// <param name="value">The numeric replay ID.</param>
        public ReplayToken(long value)
        {
            _number = value;
            IsNumeric = true;
            Value = value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ReplayToken"/> struct from text.
        /// Text in canonical decimal form (optional '-', no leading zeros or whitespace) yields a numeric token; any other text is kept unchanged.
        /// </summary>
        /// <param name="value">The replay ID text.</param>
        /// <exception cref="ArgumentNullException"><paramref name="value"/> is <c>null</c>.</exception>
        /// <exception cref="ArgumentException"><paramref name="value"/> is empty or whitespace.</exception>
        public ReplayToken(string value)
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("The replay ID must not be empty or whitespace.", nameof(value));
            }

            IsNumeric = long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _number)
                && string.Equals(_number.ToString(CultureInfo.InvariantCulture), value, StringComparison.Ordinal);
            _number = IsNumeric ? _number : 0L;
            Value = value;
        }

        /// <summary>
        /// Gets the Salesforce sentinel (-1) that requests only new events.
        /// </summary>
        public static ReplayToken NewEvents => new ReplayToken(-1L);

        /// <summary>
        /// Gets the Salesforce sentinel (-2) that requests all retained events.
        /// </summary>
        public static ReplayToken AllRetained => new ReplayToken(-2L);

        /// <summary>
        /// Gets the canonical text of the ID.
        /// </summary>
        public string Value { get; }

        /// <summary>
        /// Gets a value indicating whether the ID is numeric.
        /// </summary>
        public bool IsNumeric { get; }

        /// <summary>
        /// Creates a token from a value read off the wire.
        /// </summary>
        /// <param name="value">An integer, a string, or a <see cref="JValue"/> holding either.</param>
        /// <returns>The replay token.</returns>
        /// <exception cref="ArgumentException">
        /// <paramref name="value"/> is <c>null</c>, empty, out of the <see cref="long"/> range, or of an unsupported type.
        /// </exception>
        public static ReplayToken FromWire(object value)
        {
            var raw = value is JValue json ? json.Value : value;

            switch (raw)
            {
                case long number:
                    return new ReplayToken(number);
                case int number:
                    return new ReplayToken(number);
                case short number:
                    return new ReplayToken(number);
                case byte number:
                    return new ReplayToken(number);
                case ulong number when number <= long.MaxValue:
                    return new ReplayToken((long)number);
                case string text:
                    return new ReplayToken(text);
                default:
                    throw new ArgumentException(
                        $"Unsupported replay ID: {raw?.GetType().Name ?? "null"}.",
                        nameof(value));
            }
        }

        /// <summary>
        /// Converts a numeric ID to a <see cref="ReplayToken"/>.
        /// </summary>
        /// <param name="value">The numeric replay ID.</param>
        public static implicit operator ReplayToken(long value) => new ReplayToken(value);

        /// <summary>
        /// Determines whether two tokens have the same <see cref="Value"/>.
        /// </summary>
        /// <param name="left">The first token.</param>
        /// <param name="right">The second token.</param>
        public static bool operator ==(ReplayToken left, ReplayToken right) => left.Equals(right);

        /// <summary>
        /// Determines whether two tokens have different <see cref="Value"/>s.
        /// </summary>
        /// <param name="left">The first token.</param>
        /// <param name="right">The second token.</param>
        public static bool operator !=(ReplayToken left, ReplayToken right) => !left.Equals(right);

        /// <summary>
        /// Gets the ID as a number.
        /// </summary>
        /// <param name="value">The numeric ID, or 0 when the token is not numeric.</param>
        /// <returns><c>true</c> if the token is numeric.</returns>
        public bool TryGetInt64(out long value)
        {
            value = _number;
            return IsNumeric;
        }

        /// <summary>
        /// Gets the value to put in an outgoing message.
        /// </summary>
        /// <returns>A boxed <see cref="long"/> for numeric tokens, otherwise the string.</returns>
        /// <exception cref="InvalidOperationException">The token is <c>default(ReplayToken)</c>.</exception>
        public object ToWireValue()
        {
            if (IsNumeric)
            {
                return _number;
            }

            return Value ?? throw new InvalidOperationException("A default ReplayToken has no value.");
        }

        /// <inheritdoc/>
        public bool Equals(ReplayToken other)
        {
            return string.Equals(Value, other.Value, StringComparison.Ordinal);
        }

        /// <inheritdoc/>
        public override bool Equals(object obj)
        {
            return obj is ReplayToken other && Equals(other);
        }

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            return Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
        }

        /// <summary>
        /// Returns <see cref="Value"/>.
        /// </summary>
        /// <returns>The canonical text, or <c>null</c> for <c>default(ReplayToken)</c>.</returns>
        public override string ToString()
        {
            return Value;
        }
    }
}
