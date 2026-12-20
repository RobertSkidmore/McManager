using System;
using System.Collections.Generic;
using System.Linq;
using McManager.Agent;
using Xunit;

namespace McManager.Tests;

public class RetentionTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 21, 0, 0);

    private static List<(string, DateTime)> Daily(int days, params int[] hours)
    {
        var list = new List<(string, DateTime)>();
        for (var d = 0; d < days; d++)
            foreach (var h in hours)
            {
                var at = Now.Date.AddDays(-d).AddHours(h);
                if (at <= Now) list.Add(($"d{d}h{h}", at));
            }
        return list;
    }

    private static HashSet<string> Keep(List<(string, DateTime)> b) => BackupService.PickKeep(b, Now, 10, 3, 5, 2);

    [Fact]
    public void Two_a_day_matches_the_users_example()
    {
        // 08:00 and 20:00 every day for 30 days.
        var keep = Keep(Daily(30, 8, 20));
        var expected = new[] { "d0h20", "d0h8", "d1h20", "d2h20", "d3h20", "d4h20", "d6h20", "d8h20", "d10h20", "d12h20" };
        Assert.Equal(expected.OrderBy(x => x), keep.OrderBy(x => x));
    }

    [Fact]
    public void Missing_days_take_the_next_older_backup()
    {
        // Nobody played on days 2, 3 and 8, so no backups exist then.
        var b = Daily(30, 20).Where(x => !new[] { "d2h20", "d3h20", "d8h20" }.Contains(x.Item1)).ToList();
        var keep = Keep(b);
        Assert.Equal(10, keep.Count);
        // 3 newest = days 0, 1, 4; day 2/3 slots are covered by older picks; then every other day.
        Assert.Contains("d0h20", keep);
        Assert.Contains("d4h20", keep);
        Assert.Contains("d9h20", keep);      // day 8 had none, so day 9 stands in
        Assert.DoesNotContain("d8h20", keep);
    }

    [Fact]
    public void Fewer_backups_than_the_total_are_all_kept()
    {
        var b = Daily(4, 20);
        Assert.Equal(4, Keep(b).Count);
    }

    [Fact]
    public void Never_deletes_while_there_are_no_more_than_the_total()
    {
        // The server's real backups on 2026-11-15: uneven, with a 4-day gap.
        var now = new DateTime(2026, 11, 15, 20, 40, 0);
        var stamps = new[] { "11-15 20:19", "11-11 18:36", "11-10 20:31", "11-10 05:38", "11-09 17:38", "11-08 12:50", "11-08 00:50", "11-07 12:50", "11-06 08:48", "11-05 20:47" };
        var b = stamps.Select(s => (s, DateTime.Parse("2026-" + s))).ToList();
        Assert.Equal(10, BackupService.PickKeep(b, now, 10, 3, 5, 2).Count);
        // One more backup: exactly one goes, and it's one of the tightly packed ones, not the newest or oldest spread.
        b.Add(("11-16 08:00", new DateTime(2026, 11, 16, 8, 0, 0)));
        var keep = BackupService.PickKeep(b, now.AddHours(12), 10, 3, 5, 2);
        Assert.Equal(10, keep.Count);
        Assert.Contains("11-16 08:00", keep);
        Assert.Contains("11-06 08:48", keep);
    }

    [Fact]
    public void Settings_change_the_shape()
    {
        var keep = BackupService.PickKeep(Daily(60, 20), Now, total: 6, recent: 1, dailyDays: 2, spacingDays: 7);
        Assert.Equal(new[] { "d0h20", "d1h20", "d8h20", "d15h20", "d22h20", "d29h20" }.OrderBy(x => x), keep.OrderBy(x => x));
    }
}
