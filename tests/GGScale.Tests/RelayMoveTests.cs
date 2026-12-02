using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GGScale.Json;
using Xunit;

namespace GGScale.Tests
{
    public class RelayMoveTests
    {
        private static readonly DateTimeOffset Start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        private static JsonValue Creds(params string[] urls)
        {
            var arr = JsonValue.NewArray();
            foreach (var u in urls)
            {
                arr.Add(JsonValue.Of(u));
            }
            return JsonValue.NewObject()
                .Set("username", JsonValue.Of("u")).Set("password", JsonValue.Of("p"))
                .Set("ttl", JsonValue.Of(300L)).Set("realm", JsonValue.Of("ggscale"))
                .Set("urls", arr).Set("region", JsonValue.Of("us-east"));
        }

        private static JsonValue Notice(DateTimeOffset moveBy, params string[] urls)
        {
            var arr = string.Join(",", urls.Select(u => "\"" + u + "\""));
            return JsonValue.Parse("{\"turn_urls\":[" + arr + "],\"move_by\":\"" + moveBy.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") + "\"}");
        }

        private static GGScaleClient NewClient(FakeTransport ft, FakeClock clock, IGGScaleLogger? logger = null)
        {
            var c = new GGScaleClient(new GGScaleClientOptions { ApiKey = "pk", Transport = ft, Clock = clock, Logger = logger });
            c.SetSession(new Session("tok", "ref", 1, clock.UtcNow.AddHours(1)));
            return c;
        }

        private static async Task<(GGScaleClient Client, FakeTransport Transport, FakeClock Clock, List<RelayMoveRequestedEventArgs> Events)> WithCredsAsync(params string[] urls)
        {
            var ft = new FakeTransport { Respond = _ => Creds("turn:b") };
            ft.EnqueueResult(Creds(urls));
            var clock = new FakeClock(Start);
            var c = NewClient(ft, clock);
            await c.Relay.GetCredentialsAsync("m1", "us-east");
            var events = new List<RelayMoveRequestedEventArgs>();
            c.Relay.RelayMoveRequested += (_, e) => events.Add(e);
            c.Relay.Jitter = _ => TimeSpan.Zero;
            return (c, ft, clock, events);
        }

        [Fact]
        public async Task Draining_for_my_relay_should_raise_RelayMoveRequested_with_new_credentials()
        {
            var (c, ft, _, events) = await WithCredsAsync("turn:a");
            var moveBy = Start.AddMinutes(10);

            await c.Relay.HandleDrainingAsync(Notice(moveBy, "turn:a"), default);

            var e = Assert.Single(events);
            Assert.Equal("turn:b", string.Join(",", e.Credentials.Urls));
            Assert.Equal(moveBy, e.MoveBy);
            Assert.Equal("turn:a", string.Join(",", e.DrainingUrls));
            var q = ft.LastRequest!;
            Assert.Equal("turn:a", q.QueryValue("move_from"));
            Assert.Equal("m1", q.QueryValue("match_id"));
            Assert.Equal("us-east", q.QueryValue("region"));
        }

        [Fact]
        public async Task Draining_for_another_relay_should_do_nothing()
        {
            var (c, ft, _, events) = await WithCredsAsync("turn:a");

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:z"), default);

            Assert.Empty(events);
            Assert.Equal(1, ft.CallCount);
        }

        [Fact]
        public async Task Draining_before_any_credentials_should_do_nothing()
        {
            var ft = new FakeTransport();
            var c = NewClient(ft, new FakeClock(Start));
            var raised = false;
            c.Relay.RelayMoveRequested += (_, _) => raised = true;

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);

            Assert.False(raised);
            Assert.Equal(0, ft.CallCount);
        }

        [Fact]
        public async Task Jitter_should_be_cut_to_move_by()
        {
            var (c, _, _, _) = await WithCredsAsync("turn:a");
            var max = TimeSpan.MinValue;
            c.Relay.Jitter = m => { max = m; return TimeSpan.Zero; };

            await c.Relay.HandleDrainingAsync(Notice(Start.AddSeconds(10), "turn:a"), default);

            Assert.Equal(TimeSpan.FromSeconds(10), max);
        }

        [Fact]
        public async Task Jitter_should_be_at_most_60_seconds()
        {
            var (c, _, _, _) = await WithCredsAsync("turn:a");
            var max = TimeSpan.MinValue;
            c.Relay.Jitter = m => { max = m; return TimeSpan.Zero; };

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);

            Assert.Equal(TimeSpan.FromSeconds(60), max);
        }

        [Fact]
        public async Task Past_move_by_should_move_at_once()
        {
            var (c, _, _, events) = await WithCredsAsync("turn:a");
            var max = TimeSpan.MinValue;
            c.Relay.Jitter = m => { max = m; return TimeSpan.Zero; };

            await c.Relay.HandleDrainingAsync(Notice(Start.AddSeconds(-5), "turn:a"), default);

            Assert.Equal(TimeSpan.Zero, max);
            Assert.Single(events);
        }

        [Fact]
        public async Task Jitter_should_wait_on_the_client_clock_before_the_request()
        {
            var (c, ft, clock, _) = await WithCredsAsync("turn:a");
            c.Relay.Jitter = _ => TimeSpan.FromSeconds(7);

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);

            Assert.Contains(TimeSpan.FromSeconds(7), clock.Delays);
            Assert.Equal(2, ft.CallCount);
        }

        [Fact]
        public async Task Two_notices_should_move_only_for_the_matching_relay()
        {
            var (c, _, _, events) = await WithCredsAsync("turn:a");

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:z"), default);
            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:y", "turn:a"), default);

            var e = Assert.Single(events);
            Assert.Equal("turn:y,turn:a", string.Join(",", e.DrainingUrls));
        }

        [Fact]
        public async Task Move_should_use_the_first_shared_url_as_move_from()
        {
            var (c, ft, _, _) = await WithCredsAsync("turn:a", "turn:b2");

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:b2", "turn:a"), default);

            Assert.Equal("turn:b2", ft.LastRequest!.QueryValue("move_from"));
        }

        [Fact]
        public async Task Failed_credential_request_should_not_throw_or_raise()
        {
            var ft = new FakeTransport();
            ft.EnqueueResult(Creds("turn:a"));
            var clock = new FakeClock(Start);
            var logger = new RecordingLogger();
            var c = NewClient(ft, clock, logger);
            await c.Relay.GetCredentialsAsync("m1", "us-east");
            ft.Respond = _ => throw new GGScaleException(503, "no_relay", "none", TimeSpan.Zero);
            var raised = false;
            c.Relay.RelayMoveRequested += (_, _) => raised = true;
            c.Relay.Jitter = _ => TimeSpan.Zero;

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);

            Assert.False(raised);
            Assert.Contains(logger.WsEvents, w => w.EventName == "relay_move_failed");
        }

        [Fact]
        public async Task Draining_with_expired_match_should_retry_without_match_id()
        {
            var (c, ft, _, events) = await WithCredsAsync("turn:a");
            ft.EnqueueError(new GGScaleException(403, "forbidden", "no match"));
            ft.EnqueueResult(Creds("turn:b"));

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);

            Assert.Single(events);
            var reqs = ft.Requests;
            Assert.Equal(3, reqs.Count);
            Assert.Equal("m1", reqs[1].QueryValue("match_id"));
            Assert.Null(reqs[2].QueryValue("match_id"));
            Assert.Equal("turn:a", reqs[2].QueryValue("move_from"));
            Assert.Equal("us-east", reqs[2].QueryValue("region"));
        }

        [Fact]
        public async Task Draining_without_match_id_should_not_retry_on_403()
        {
            var ft = new FakeTransport();
            ft.EnqueueResult(Creds("turn:a"));
            var c = NewClient(ft, new FakeClock(Start));
            await c.Relay.GetCredentialsAsync();
            ft.Respond = _ => throw new GGScaleException(403, "forbidden", "no");
            c.Relay.Jitter = _ => TimeSpan.Zero;

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);

            Assert.Equal(2, ft.CallCount);
        }

        private sealed class BlockingClock : IGGClock
        {
            public readonly TaskCompletionSource<bool> Waiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public DateTimeOffset UtcNow => Start;

            public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
            {
                Waiting.TrySetResult(true);
                return Task.Delay(Timeout.Infinite, cancellationToken);
            }
        }

        [Fact]
        public async Task Dispose_during_jitter_should_stop_the_move()
        {
            var ft = new FakeTransport();
            ft.EnqueueResult(Creds("turn:a"));
            var clock = new BlockingClock();
            var c = new GGScaleClient(new GGScaleClientOptions { ApiKey = "pk", Transport = ft, Clock = clock });
            c.SetSession(new Session("tok", "ref", 1, Start.AddHours(1)));
            await c.Relay.GetCredentialsAsync("m1", "us-east");
            var raised = false;
            c.Relay.RelayMoveRequested += (_, _) => raised = true;
            c.Relay.Jitter = _ => TimeSpan.FromSeconds(5);

            var move = c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);
            await clock.Waiting.Task;
            c.Dispose();
            await move;

            Assert.False(raised);
            Assert.Equal(1, ft.CallCount);
        }

        [Fact]
        public async Task Realtime_pump_should_not_queue_relay_draining_for_the_game()
        {
            var ft = new FakeTransport { Respond = _ => Creds("turn:b") };
            ft.EnqueueResult(Creds("turn:a"));
            var clock = new FakeClock(Start);
            var c = new GGScaleClient(new GGScaleClientOptions { ApiKey = "pk", BaseUrl = "http://api.test", Transport = ft, Clock = clock });
            c.SetSession(new Session("tok", "ref", 1, Start.AddHours(1)));
            await c.Relay.GetCredentialsAsync("m1", "us-east");
            c.Relay.Jitter = _ => TimeSpan.Zero;
            var moved = new TaskCompletionSource<RelayMoveRequestedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            c.Relay.RelayMoveRequested += (_, e) => moved.TrySetResult(e);
            var adapter = new FakeSocketAdapter();
            var rc = await c.DialRealtimeAsync(adapter);

            adapter.Push("{\"type\":\"relay.draining\",\"payload\":{\"turn_urls\":[\"turn:a\"],\"move_by\":\"2026-01-01T00:10:00Z\"}}");
            adapter.Push("{\"type\":\"party_update\",\"payload\":{}}");
            var next = await rc.ReadMessageAsync();
            var e = await moved.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal("party_update", next!.Type);
            Assert.Equal("turn:b", string.Join(",", e.Credentials.Urls));
            await rc.DisposeAsync();
        }

        [Fact]
        public async Task Dispose_twice_should_not_throw_and_a_late_notice_should_do_nothing()
        {
            var ft = new FakeTransport();
            ft.EnqueueResult(Creds("turn:a"));
            var logger = new RecordingLogger();
            var c = NewClient(ft, new FakeClock(Start), logger);
            await c.Relay.GetCredentialsAsync("m1", "us-east");
            var raised = false;
            c.Relay.RelayMoveRequested += (_, _) => raised = true;
            c.Relay.Jitter = _ => TimeSpan.Zero;

            c.Dispose();
            c.Dispose();
            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);

            Assert.False(raised);
            Assert.Equal(1, ft.CallCount);
            Assert.Empty(logger.WsEvents);
        }

        [Fact]
        public async Task Same_notice_twice_in_flight_should_move_once()
        {
            var (c, ft, _, events) = await WithCredsAsync("turn:a");
            var inside = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            c.Relay.Jitter = _ => TimeSpan.FromSeconds(1);
            var notice = Notice(Start.AddMinutes(10), "turn:a");
            ft.EnqueueStep(async (_, _) =>
            {
                inside.TrySetResult(true);
                await release.Task;
                return new GGResponse(200, Creds("turn:b"));
            });

            var first = c.Relay.HandleDrainingAsync(notice, default);
            await inside.Task;
            await c.Relay.HandleDrainingAsync(notice, default);
            release.SetResult(true);
            await first;

            Assert.Single(events);
            Assert.Equal(2, ft.CallCount);
        }

        [Fact]
        public async Task Move_should_fire_when_KeepFresh_already_fetched_another_relay()
        {
            var (c, ft, _, events) = await WithCredsAsync("turn:a");
            ft.EnqueueResult(Creds("turn:c"));
            await c.Relay.GetCredentialsAsync("m1", "us-east"); // a KeepFresh tick

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);

            Assert.Single(events);
            Assert.Equal("turn:a", ft.LastRequest!.QueryValue("move_from"));
        }

        [Fact]
        public async Task Move_should_use_the_newest_request_when_a_call_lands_during_jitter()
        {
            var (c, ft, _, events) = await WithCredsAsync("turn:a");
            ft.EnqueueResult(Creds("turn:c"));
            c.Relay.Jitter = _ =>
            {
                c.Relay.GetCredentialsAsync("m2", "us-east").GetAwaiter().GetResult();
                return TimeSpan.FromSeconds(1);
            };

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);

            Assert.Single(events);
            Assert.Equal("m2", ft.LastRequest!.QueryValue("match_id"));
        }

        [Fact]
        public async Task Same_notice_after_a_move_should_do_nothing()
        {
            var (c, ft, _, events) = await WithCredsAsync("turn:a");
            var notice = Notice(Start.AddMinutes(10), "turn:a");

            await c.Relay.HandleDrainingAsync(notice, default);
            await c.Relay.HandleDrainingAsync(notice, default);

            Assert.Single(events);
            Assert.Equal(2, ft.CallCount);
        }

        [Fact]
        public async Task Issued_urls_should_drop_the_oldest_after_64()
        {
            var (c, ft, _, events) = await WithCredsAsync("turn:a");
            for (var i = 0; i < 64; i++)
            {
                ft.EnqueueResult(Creds("turn:n" + i));
                await c.Relay.GetCredentialsAsync("m1", "us-east");
            }

            await c.Relay.HandleDrainingAsync(Notice(Start.AddMinutes(10), "turn:a"), default);

            Assert.Empty(events);
        }
    }
}
