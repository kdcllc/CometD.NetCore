using System;
using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client.Extension;
using CometD.NetCore.Tests.TestInfrastructure;

using Newtonsoft.Json.Linq;

using Xunit;

namespace CometD.NetCore.Tests.Client.Extension
{
    public class TimesyncClientExtensionTests
    {
        private readonly TimesyncClientExtension _sut = new TimesyncClientExtension();

        [Fact]
        public void SendMeta_AddsTimesyncAsJsonStringWithLocalTime()
        {
            var message = Connect();
            var before = LocalNowMs();

            Assert.True(_sut.SendMeta(null, message));
            var after = LocalNowMs();

            // CHARACTERIZATION: suspected bug — timesync is a JSON string, not an object.
            var raw = Assert.IsType<string>(message.GetExt(false)["timesync"]);
            var sync = JObject.Parse(raw);

            // CHARACTERIZATION: suspected bug — tc is derived from local time, not UTC.
            Assert.InRange((long)sync["tc"], before, after);
            Assert.Equal(0, (int)sync["l"]);
            Assert.Equal(0, (int)sync["o"]);
        }

        [Fact]
        public void SendMeta_AfterSync_ReportsLagAndOffsetAndKeepsOtherExt()
        {
            Sync(ageMs: 1000, serverAheadMs: 5000);
            var message = Connect();
            message.GetExt(true)["keep"] = 1;

            _sut.SendMeta(null, message);

            var sync = JObject.Parse((string)message.GetExt(false)["timesync"]);
            Assert.Equal(_sut.Lag, (int)sync["l"]);
            Assert.Equal(_sut.Offset, (int)sync["o"]);
            Assert.Equal(1, message.GetExt(false)["keep"]);
        }

        [Fact]
        public void ReceiveMeta_FirstSample_SetsHalfRoundTripLagAndOffset()
        {
            var elapsed = Sync(ageMs: 1000, serverAheadMs: 5000);

            Assert.InRange(_sut.Lag, 400, 401 + (elapsed / 2));
            Assert.Equal(5000, _sut.Offset + _sut.Lag);
        }

        [Fact]
        public void ReceiveMeta_SecondSample_AveragesWithPrevious()
        {
            var first = Sync(ageMs: 1000, serverAheadMs: 5000);
            var second = Sync(ageMs: 3000, serverAheadMs: 9000);

            var slack = first + second + 2;
            Assert.InRange(_sut.Lag, 900, 900 + slack);
            Assert.InRange(_sut.Offset, 6100 - slack, 6100);
        }

        [Fact]
        public void ReceiveMeta_StringValues_AreParsed()
        {
            var tc = LocalNowMs() - 1000;

            Apply(new Dictionary<string, object>
            {
                ["tc"] = tc.ToString(),
                ["ts"] = (tc + 5000).ToString(),
                ["p"] = "200",
            });

            Assert.Equal(5000, _sut.Offset + _sut.Lag);
            Assert.True(_sut.Lag >= 400);
        }

        [Fact]
        public void ReceiveMeta_WithoutExtOrNullTimesync_LeavesValuesAtZero()
        {
            var nullSync = Connect();
            nullSync.GetExt(true)["timesync"] = null;

            Assert.True(_sut.ReceiveMeta(null, Connect()));
            Assert.True(_sut.ReceiveMeta(null, nullSync));

            Assert.Equal(0, _sut.Lag);
            Assert.Equal(0, _sut.Offset);
        }

        [Fact]
        public void ReceiveMeta_ExtWithoutTimesyncKey_IsIgnored()
        {
            var message = Connect();
            message.GetExt(true)["replay"] = true;

            // FIXED (B51): an ext lacking "timesync" is ignored.
            Assert.True(_sut.ReceiveMeta(null, message));
            Assert.Equal(0, _sut.Lag);
            Assert.Equal(0, _sut.Offset);
        }

        [Fact]
        public void ReceiveMeta_WireShapedTimesync_UpdatesLagAndOffset()
        {
            var tc = LocalNowMs() - 1000;
            var reply = BayeuxMessages.ConnectSuccess();
            reply["ext"] = new Dictionary<string, object>
            {
                ["timesync"] = new Dictionary<string, object> { ["tc"] = tc, ["ts"] = tc + 5000, ["p"] = 200 },
            };
            var message = BayeuxMessages.ToMessage(reply);
            Assert.IsType<JObject>(message.GetExt(false)["timesync"]);

            // FIXED (B52): a parsed (JObject) timesync is read like a dictionary.
            Assert.True(_sut.ReceiveMeta(null, message));
            Assert.True(_sut.Lag >= 400);
            Assert.Equal(5000, _sut.Offset + _sut.Lag);
        }

        [Fact]
        public void ServerTime_IsLocalNowPlusOffset()
        {
            Sync(ageMs: 1000, serverAheadMs: 60000);

            var before = LocalNowMs();
            var serverTime = _sut.ServerTime;
            var after = LocalNowMs();

            Assert.InRange(serverTime - _sut.Offset, before, after);
        }

        [Fact]
        public void SendAndReceive_ReturnTrueAndLeaveMessageUnchanged()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.Event("/a", "x"));
            var before = message.Json;

            Assert.True(_sut.Send(null, message));
            Assert.True(_sut.Receive(null, message));
            Assert.Equal(before, message.Json);
        }

        private static long LocalNowMs() => (DateTime.Now.Ticks - 621355968000000000) / 10000;

        private static IMutableMessage Connect()
            => BayeuxMessages.ToMessage(BayeuxMessages.ConnectSuccess());

        // Feeds one sample with p = 200 and returns the milliseconds that elapsed while doing so.
        private int Sync(long ageMs, long serverAheadMs)
        {
            var start = LocalNowMs();
            var tc = start - ageMs;

            Apply(new Dictionary<string, object> { ["tc"] = tc, ["ts"] = tc + serverAheadMs, ["p"] = 200 });

            return (int)(LocalNowMs() - start);
        }

        private void Apply(Dictionary<string, object> sync)
        {
            var message = Connect();
            message.GetExt(true)["timesync"] = sync;
            Assert.True(_sut.ReceiveMeta(null, message));
        }
    }
}
