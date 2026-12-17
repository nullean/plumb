using AwesomeAssertions;
using CsCheck;

namespace Nullean.Plumb.Tests;

/// <summary>Properties of the pieces of jobs that have rules, over generated inputs that CsCheck shrinks to the smallest failing one.</summary>
public class JobPropertyTests
{
	private static readonly TimeZoneInfo Amsterdam = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");
	private static readonly TimeZoneInfo Kolkata = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
	private static readonly TimeZoneInfo[] Zones = [TimeZoneInfo.Utc, Amsterdam, Kolkata];
	private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

	private static readonly Gen<DateTimeOffset> Instant = Gen
		.Int[0, 5 * 365 * 24 * 60]
		.Select(Gen.Int[0, 59])
		.Select((minutes, seconds) => Epoch.AddMinutes(minutes).AddSeconds(seconds));

	private static readonly Gen<TimeZoneInfo> Zone = Gen.Int[0, Zones.Length - 1].Select(i => Zones[i]);

	// a cron over lists of minutes and hours, with the day fields free: what most schedules are
	private static readonly Gen<(int[] Minutes, int[] Hours, string Text)> Daily = Gen
		.Int[0, 59]
		.HashSet[1, 4]
		.Select(Gen.Int[0, 23].HashSet[1, 4])
		.Select((minutes, hours) =>
		{
			var m = minutes.Order().ToArray();
			var h = hours.Order().ToArray();
			return (m, h, $"{string.Join(',', m)} {string.Join(',', h)} * * *");
		});

	[Test]
	public void The_next_time_is_after_the_one_given_and_on_the_schedule()
	{
		Gen.Select(Daily, Instant, Zone).Sample(
			(daily, after, zone) =>
			{
				var next = CronExpression.Parse(daily.Text).Next(after, zone)!.Value;
				var local = TimeZoneInfo.ConvertTime(next, zone);
				var onSchedule = daily.Minutes.Contains(local.Minute) && daily.Hours.Contains(local.Hour);
				// a time the clock jumped over fires at the end of the gap, where the offset changes
				var atGapEnd = local.Offset != TimeZoneInfo.ConvertTime(next.AddMinutes(-1), zone).Offset;
				return next > after && local.Second == 0 && (onSchedule || atGapEnd);
			},
			iter: 2000
		);
	}

	[Test]
	public void No_time_of_the_schedule_is_skipped_in_a_zone_without_daylight_saving()
	{
		var zones = Gen.Int[0, 1].Select(i => i == 0 ? TimeZoneInfo.Utc : Kolkata);
		Gen.Select(Daily, Instant, zones).Sample(
			(daily, after, zone) =>
			{
				var cron = CronExpression.Parse(daily.Text);
				var next = cron.Next(after, zone)!.Value;
				// every minute between the two is checked: none of them is on the schedule
				var minute = new DateTimeOffset(after.Year, after.Month, after.Day, after.Hour, after.Minute, 0, TimeSpan.Zero).AddMinutes(1);
				for (; minute < next; minute = minute.AddMinutes(1))
				{
					var local = TimeZoneInfo.ConvertTime(minute, zone);
					if (daily.Minutes.Contains(local.Minute) && daily.Hours.Contains(local.Hour))
						return false;
				}
				return true;
			},
			iter: 300
		);
	}

	[Test]
	public void The_times_of_a_schedule_go_forward_in_any_zone()
	{
		Gen.Select(Daily, Instant, Zone).Sample(
			(daily, from, zone) =>
			{
				var times = CronExpression.Parse(daily.Text).Occurrences(from, zone).Take(12).ToList();
				return times.Count == 12 && times.Zip(times.Skip(1), (a, b) => a < b).All(ok => ok) && times[0] > from;
			},
			iter: 500
		);
	}

	[Test]
	public void A_time_asked_for_after_another_is_the_next_one_in_the_list()
	{
		Gen.Select(Daily, Instant, Zone).Sample(
			(daily, from, zone) =>
			{
				var cron = CronExpression.Parse(daily.Text);
				var times = cron.Occurrences(from, zone).Take(6).ToList();
				return times.Zip(times.Skip(1), (a, b) => cron.Next(a, zone) == b).All(ok => ok);
			},
			iter: 500
		);
	}

	[Test]
	public void Cron_text_is_read_back_as_the_same_expression()
	{
		Daily.Sample(
			daily =>
			{
				var cron = CronExpression.Parse(daily.Text);
				return CronExpression.TryParse(cron.ToString(), out var again) && again == cron && again.ToString() == cron.ToString();
			},
			iter: 1000
		);
	}

	[Test]
	public void The_factories_make_what_their_text_says()
	{
		var hour = Gen.Int[0, 23];
		var minute = Gen.Int[0, 59];
		Gen.Select(hour, minute).Sample(
			(h, m) =>
			{
				var daily = CronExpression.Daily(h, m);
				return daily.ToString() == $"{m} {h} * * *" && CronExpression.Parse(daily.ToString()) == daily;
			},
			iter: 500
		);
		Gen.Int[1, 59].Sample(n => CronExpression.Parse(CronExpression.EveryMinutes(n).ToString()) == CronExpression.EveryMinutes(n), iter: 100);
	}

	[Test]
	public void Anything_that_is_not_cron_is_refused_with_a_message_and_never_throws()
	{
		Gen.String[0, 40].Sample(
			text =>
			{
				var ok = CronExpression.TryParse(text, out var value, out var error);
				return ok ? error is null && value.ToString().Length > 0 : !string.IsNullOrEmpty(error);
			},
			iter: 3000
		);
	}

	[Test]
	public void A_backoff_never_shortens_and_never_passes_its_cap()
	{
		var wait = Gen.Int[0, 10_000].Select(i => TimeSpan.FromSeconds(i));
		var factor = Gen.Double[1, 10];
		var cap = Gen.Int[0, 86_400].Select(i => TimeSpan.FromSeconds(i));
		Gen.Select(wait, factor, cap).Sample(
			(initial, f, extra) =>
			{
				var max = initial + extra;
				var backoff = Backoff.Exponential(initial, f, max);
				var delays = Enumerable.Range(1, 40).Select(backoff.Delay).ToList();
				return delays[0] == initial && delays.Zip(delays.Skip(1), (a, b) => a <= b).All(ok => ok) && delays.All(d => d <= max && d >= TimeSpan.Zero);
			},
			iter: 1000
		);
	}

	[Test]
	public void A_fixed_backoff_waits_the_same_every_time()
	{
		Gen.Int[0, 100_000].Sample(
			seconds =>
			{
				var wait = TimeSpan.FromSeconds(seconds);
				return Enumerable.Range(1, 20).All(i => Backoff.Fixed(wait).Delay(i) == wait);
			},
			iter: 200
		);
	}

	[Test]
	public void A_run_id_is_read_back_and_never_repeats()
	{
		var ids = Enumerable.Range(0, 5000).Select(_ => JobRunId.New()).ToList();

		ids.Select(i => i.Value).Should().OnlyHaveUniqueItems();
		ids.All(i => JobRunId.TryParse(i.ToString(), out var again) && again == i).Should().BeTrue();
	}

	[Test]
	public void Run_ids_sort_by_when_they_were_made()
	{
		var ids = new List<string>();
		for (var i = 0; i < 200; i++)
		{
			ids.Add(JobRunId.New().Value);
			Thread.Sleep(1);
		}

		ids.Should().BeInAscendingOrder(StringComparer.Ordinal);
	}

	[Test]
	public void Text_that_is_not_an_id_is_refused()
	{
		Gen.String[0, 80].Sample(
			text =>
			{
				var ok = JobRunId.TryParse(text, out var id);
				return !ok || (id.Value == text && text.Length is > 0 and <= 64);
			},
			iter: 2000
		);
	}

	// the store, driven by a random mix of workers, with a clock: whatever the order, a run is held by one worker at a time
	[Test]
	public void No_run_is_held_by_two_workers_at_once_whatever_the_order()
	{
		var step = Gen.Select(Gen.Int[0, 3], Gen.Int[0, 59], Gen.Int[0, 2]).Select(
			(worker, seconds, action) => (Worker: "w" + worker, Seconds: seconds, Action: action)
		);
		Gen
			.Int[1, 6]
			.Select(step.List[1, 60])
			.Sample(
				(runs, steps) =>
				{
					var store = new InMemoryJobStore();
					var t = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
					for (var i = 0; i < runs; i++)
						store
							.Create(new JobRun { Id = JobRunId.New(), Module = "M", Job = "j", CreatedAt = t, ScheduledFor = t, RunAt = t })
							.AsTask()
							.GetAwaiter()
							.GetResult();
					var holds = new Dictionary<string, (string Worker, DateTimeOffset Until)>();
					var now = t;
					foreach (var (worker, seconds, action) in steps)
					{
						now = now.AddSeconds(seconds);
						if (action == 0)
						{
							var taken = store.TryClaimNext(new JobClaim(["M/j"], worker, now, TimeSpan.FromSeconds(30))).AsTask().GetAwaiter().GetResult();
							if (taken is null)
								continue;
							// a claim is only allowed on a run no other worker still holds
							if (holds.TryGetValue(taken.Id.Value, out var held) && held.Worker != worker && held.Until >= now)
								return false;
							holds[taken.Id.Value] = (worker, now.AddSeconds(30));
						}
						else if (action == 1)
						{
							foreach (var (id, held) in holds.ToList())
							{
								var beat = store.Heartbeat(new JobRunId(id), worker, now.AddSeconds(30)).AsTask().GetAwaiter().GetResult();
								// the heartbeat of the holder works, and of anybody else does not
								if ((beat is not null) != (held.Worker == worker))
									return false;
								if (beat is not null)
									holds[id] = (worker, now.AddSeconds(30));
							}
						}
						else
						{
							foreach (var (id, held) in holds.ToList())
							{
								var run = store.Get(new JobRunId(id)).AsTask().GetAwaiter().GetResult()!;
								var written = store
									.TryUpdate(run with { Status = JobStatus.Succeeded, FinishedAt = now }, worker)
									.AsTask()
									.GetAwaiter()
									.GetResult();
								// only the holder writes
								if (written != (held.Worker == worker))
									return false;
								if (written)
									_ = holds.Remove(id);
							}
						}
					}
					return true;
				},
				iter: 300
			);
	}
}
