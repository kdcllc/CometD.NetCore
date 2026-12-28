using System;
using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client.Extension;
using CometD.NetCore.Tests.TestInfrastructure;

using Microsoft.Extensions.Logging;

using Xunit;

namespace CometD.NetCore.Tests.Client.Extension
{
    public class ErrorExtensionTests
    {
        private readonly ErrorExtension _sut = new ErrorExtension();
        private readonly List<string> _messages = new List<string>();
        private readonly List<string> _errors = new List<string>();
        private readonly List<Exception> _exceptions = new List<Exception>();

        public ErrorExtensionTests()
        {
            _sut.ConnectionMessage += (_, m) => _messages.Add(m);
            _sut.ConnectionError += (_, e) => _errors.Add(e);
            _sut.ConnectionException += (_, e) => _exceptions.Add(e);
        }

        [Theory]
        [InlineData("403::Unknown client")]
        [InlineData("401::Authentication invalid")]
        public void ReceiveMeta_ErrorReply_RaisesConnectionErrorOnly(string error)
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.ConnectFailure(error));

            Assert.True(_sut.ReceiveMeta(null, message));

            Assert.Equal(error, Assert.Single(_errors));
            Assert.Empty(_messages);
            Assert.Empty(_exceptions);
        }

        [Fact]
        public void ReceiveMeta_SuccessfulReply_RaisesConnectionMessageWithJson()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.ConnectSuccess());

            Assert.True(_sut.ReceiveMeta(null, message));

            Assert.Equal(message.Json, Assert.Single(_messages));
            Assert.Empty(_errors);
            Assert.Empty(_exceptions);
        }

        [Fact]
        public void ReceiveMeta_ExceptionEntry_RaisesConnectionException()
        {
            var failure = new InvalidOperationException("boom");
            var message = BayeuxMessages.ToMessage(new Dictionary<string, object> { ["channel"] = ChannelFields.META_CONNECT });
            message["exception"] = failure;

            Assert.True(_sut.ReceiveMeta(null, message));

            Assert.Same(failure, Assert.Single(_exceptions));
            Assert.Empty(_errors);
        }

        [Fact]
        public void ReceiveMeta_SuccessWithErrorAndException_RaisesAllThree()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.ConnectSuccess());
            message["error"] = "500::x";
            message["exception"] = new TimeoutException();

            _sut.ReceiveMeta(null, message);

            Assert.Single(_messages);
            Assert.Single(_errors);
            Assert.Single(_exceptions);
        }

        [Theory]
        [InlineData("serialized", "serialized")]
        [InlineData(42, "42")]
        [InlineData(null, "")]
        public void ReceiveMeta_NonExceptionExceptionEntry_WrapsItAndRaisesError(object value, string expected)
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.ConnectFailure("e"));
            message["exception"] = value;

            // FIXED (B55): a non-Exception "exception" value is wrapped and the error is still raised.
            Assert.True(_sut.ReceiveMeta(null, message));
            Assert.Equal(expected, Assert.IsType<Exception>(Assert.Single(_exceptions)).Message);
            Assert.Equal("e", Assert.Single(_errors));
        }

        [Fact]
        public void ReceiveMeta_NullError_RaisesEmptyConnectionError()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.ConnectFailure("e"));
            message["error"] = null;

            // FIXED (B56): a null error value raises ConnectionError with an empty string.
            Assert.True(_sut.ReceiveMeta(null, message));
            Assert.Equal(string.Empty, Assert.Single(_errors));
        }

        [Fact]
        public void ReceiveMeta_WithoutSubscribers_ReturnsTrue()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.ConnectSuccess());
            message["error"] = "e";
            message["exception"] = new TimeoutException();

            Assert.True(new ErrorExtension().ReceiveMeta(null, message));
        }

        [Fact]
        public void Logger_LogsMetaTrafficAtDebug()
        {
            var logger = new ListLogger();
            var sut = new ErrorExtension(logger);
            var message = BayeuxMessages.ToMessage(BayeuxMessages.ConnectFailure("e"));

            Assert.True(sut.ReceiveMeta(null, message));
            Assert.True(sut.SendMeta(null, message));

            Assert.Equal(
                new[]
                {
                    (LogLevel.Debug, $"ReceiveMeta: {message.Json}"),
                    (LogLevel.Debug, $"SendMeta: {message.Json}"),
                },
                logger.Entries);
        }

        [Fact]
        public void SendReceiveAndSendMeta_ReturnTrueAndRaiseNothing()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.ConnectFailure("403::Unknown client"));
            var before = message.Json;

            Assert.True(_sut.Send(null, message));
            Assert.True(_sut.Receive(null, message));
            Assert.True(_sut.SendMeta(null, message));

            Assert.Equal(before, message.Json);
            Assert.Empty(_errors);
            Assert.Empty(_messages);
        }

        private sealed class ListLogger : ILogger
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = new List<(LogLevel Level, string Message)>();

            public IDisposable BeginScope<TState>(TState state) => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
                => Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
