import unittest
from unittest.mock import patch

from capacity import cgroup_summary, latency, paced_slots, read_cgroup


def cgroup_output(start, usage, periods, throttled, throttle_usec, io=""):
    return f"""{start:.2f}
[cpu.max]
85000 100000
[cpu.stat]
usage_usec {usage}
nr_periods {periods}
nr_throttled {throttled}
throttled_usec {throttle_usec}
[memory.max]
402653184
[memory.current]
104857600
[memory.peak]
115343360
[memory.stat]
inactive_file 20971520
[memory.swap.max]
402653184
[memory.swap.current]
1048576
[memory.events]
max 3
oom 0
oom_kill 0
[io.stat]
{io}[end]
{start + 0.02:.2f}"""


def cgroup_v1_output(start, usage, periods, throttled, throttle_nsec, bytes_read):
    return f"""{start:.2f}
[cpu.cfs_quota_us]
65000
[cpu.cfs_period_us]
100000
[cpu.stat]
nr_periods {periods}
nr_throttled {throttled}
throttled_time {throttle_nsec}
[cpuacct.usage]
{usage}
[memory.limit_in_bytes]
167772160
[memory.usage_in_bytes]
104857600
[memory.max_usage_in_bytes]
115343360
[memory.stat]
total_inactive_file 20971520
total_swap 1048576
[memory.memsw.limit_in_bytes]
335544320
[memory.failcnt]
3
[memory.oom_control]
oom_kill_disable 0
under_oom 0
oom_kill 0
[blkio.throttle.io_service_bytes]
8:0 Read {bytes_read}
8:0 Write 4096
8:0 Sync 0
8:0 Total {bytes_read + 4096}
Total {bytes_read + 4096}
[blkio.throttle.io_serviced]
8:0 Read {bytes_read // 4096}
8:0 Write 1
Total {1 + bytes_read // 4096}
[end]
{start + 0.02:.2f}"""


class CapacityMeasurements(unittest.TestCase):
    def test_usage_is_time_weighted_and_counters_are_deltas(self):
        outputs = [cgroup_output(10, 9_000_000, 32, 8, 1_000),
                   cgroup_output(12, 10_400_000, 48, 10, 3_000),
                   cgroup_output(16, 11_400_000, 60, 12, 21_000,
                                 "7:0 rbytes=4096 wbytes=8192 rios=1 wios=2\n"
                                 "7:1 rbytes=0 wbytes=4096 rios=0 wios=1\n")]
        host_reads = [9.5, 9.7, 11.4, 11.6, 15.2, 15.4]
        with patch("capacity.docker", side_effect=outputs), patch("capacity.time.monotonic", side_effect=host_reads):
            samples = [read_cgroup("fixture", "2") for _ in outputs]
        result = cgroup_summary(samples, 0.85, 384)
        self.assertEqual(result["sample_issues"], [])
        self.assertEqual(result["cgroup_elapsed_seconds"], 6)
        self.assertEqual(result["host_sample_span_seconds"], 5.9)
        self.assertEqual(result["mean_cpu_percent_one_core"], 40)
        self.assertEqual(result["max_interval_cpu_percent_one_core"], 70)
        self.assertEqual(result["cpu_throttled_periods"], 4)
        self.assertEqual(result["cpu_throttled_seconds"], 0.02)
        self.assertEqual(result["max_sampled_memory_mib"], 100)
        self.assertEqual(result["max_sampled_working_set_mib"], 80)
        self.assertEqual(result["cgroup_lifetime_peak_memory_mib"], 110)
        self.assertEqual(result["max_sampled_swap_mib"], 1)
        self.assertEqual(result["memory_events"], {"max": 0, "oom": 0, "oom_kill": 0})
        self.assertEqual(result["block_io"], {"rbytes": 4096, "wbytes": 12288, "rios": 1, "wios": 3})

    def test_flags_counter_reset_and_large_gap(self):
        with patch("capacity.docker", side_effect=[cgroup_output(10, 100, 8, 2, 20),
                                                   cgroup_output(19, 50, 1, 0, 0)]):
            samples = [read_cgroup("fixture", "2"), read_cgroup("fixture", "2")]
        result = cgroup_summary(samples, 0.85, 384)
        self.assertEqual(len(result["sample_issues"]), 2)
        self.assertIsNone(result["block_io"])

    def test_v1_converts_nanoseconds_and_uses_hierarchical_memory(self):
        outputs = [cgroup_v1_output(10, 1_000_000_000, 10, 1, 5_000_000, 4096),
                   cgroup_v1_output(12, 2_000_000_000, 15, 2, 15_000_000, 8192)]
        with patch("capacity.docker", side_effect=outputs):
            samples = [read_cgroup("fixture", "1") for _ in outputs]
        result = cgroup_summary(samples, 0.65, 160)
        self.assertEqual(result["sample_issues"], [])
        self.assertEqual(result["cpu_usage_seconds"], 1)
        self.assertEqual(result["mean_cpu_percent_one_core"], 50)
        self.assertEqual(result["cpu_throttled_seconds"], 0.01)
        self.assertEqual(result["max_sampled_working_set_mib"], 80)
        self.assertEqual(result["max_sampled_swap_mib"], 1)
        self.assertEqual(result["memory_events"], {"max": 0, "oom": None, "oom_kill": 0})
        self.assertEqual(result["block_io"], {"rbytes": 4096, "wbytes": 0, "rios": 1, "wios": 0})

    def test_operation_specific_statuses_and_timeout(self):
        result = latency([("epub_import", 200, 1, 2), ("epub_import", 201, 2, 2.5),
                          ("srs_grade", "timeout", 10, 40), ("srs_grade", 200, 40, 40.1)])
        self.assertEqual(result["epub_import"]["errors"], 1)
        self.assertEqual(result["epub_import"]["p50_ms"], 500)
        self.assertEqual(result["srs_grade"]["statuses"], {"timeout": 1, 200: 1})
        self.assertEqual(result["srs_grade"]["error_rate"], 0.5)
        self.assertEqual(result["srs_grade"]["p95_ms"], 30_000)

    def test_pacing_skips_expired_slots_and_waits_until_the_window_ends(self):
        now = 0

        def sleep(seconds):
            nonlocal now
            now += seconds

        with patch("capacity.time.monotonic", side_effect=lambda: now), patch("capacity.time.sleep", side_effect=sleep):
            starts = []
            for index in paced_slots(0, 4, 3, 12):
                starts.append((index, now))
                if index == 0:
                    now += 7

        self.assertEqual(starts, [(0, 0), (2, 7), (3, 9)])
        self.assertEqual(now, 12)


if __name__ == "__main__":
    unittest.main()
