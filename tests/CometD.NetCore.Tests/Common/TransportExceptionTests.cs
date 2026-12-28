using System;

using CometD.NetCore.Common;

using Xunit;

namespace CometD.NetCore.Tests.Common
{
    public class TransportExceptionTests
    {
        [Fact]
        public void Constructors_SetMessageAndCause()
        {
            var cause = new InvalidOperationException("inner");

            var empty = new TransportException();
            var withMessage = new TransportException("boom");
            var withCause = new TransportException("boom", cause);

            Assert.IsAssignableFrom<SystemException>(empty);
            Assert.Null(empty.InnerException);
            Assert.Equal("boom", withMessage.Message);
            Assert.Null(withMessage.InnerException);
            Assert.Equal("boom", withCause.Message);
            Assert.Same(cause, withCause.InnerException);
        }
    }
}
