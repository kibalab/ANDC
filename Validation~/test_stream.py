import unittest

from stream import CALIBRATED, Sample, Stats, report


def sample(index, size=50, valid=True):
    return Sample(index, (index - 1) / 60, 10, 5, 0, 0, 100, size, valid)


def summary(stats):
    return "\n".join(report(stats, stats, "overall", False))


class StreamTests(unittest.TestCase):
    def test_calibration_checks_its_own_bound(self):
        frame = sample(1)
        frame.peak = 0.21
        baseline = Stats()
        baseline.add(frame)
        self.assertFalse(baseline.failed)
        stats = Stats(profile=CALIBRATED)
        stats.add(frame)
        self.assertTrue(stats.failed)
        self.assertIn("1 over 0.20°", summary(stats))
        self.assertIn("Calibrated128", summary(stats))

    def test_rejection_does_not_inflate_savings(self):
        stats = Stats()
        stats.add(sample(1))
        stats.add(sample(2, size=0, valid=False))
        output = summary(stats)
        self.assertIn("24.0 → 12.0 kbps", output)
        self.assertIn("50.0% saved", output)
        self.assertIn("1 rejected   0 invalid   0 missing", output)
        self.assertTrue(stats.failed)

    def test_gaps_are_not_decode_failures(self):
        stats = Stats()
        stats.add(sample(1))
        stats.add(sample(3))
        self.assertIn("2/3 frames decoded", summary(stats))
        self.assertIn("0 rejected   0 invalid   1 missing", summary(stats))
        self.assertTrue(stats.failed)

    def test_initial_gap_and_invalid_packet(self):
        stats = Stats()
        stats.add(sample(3, valid=False))
        self.assertIn("0 rejected   1 invalid   2 missing", summary(stats))
        self.assertIn("0/3 frames decoded", summary(stats))

    def test_window_or_reset_does_not_count_history(self):
        stats = Stats(120)
        stats.add(sample(120))
        stats.add(sample(121))
        self.assertIn("48.0 → 24.0 kbps", summary(stats))
        self.assertFalse(stats.failed)
        for index in (121, 119):
            with self.assertRaises(ValueError):
                stats.add(sample(index))

    def test_all_rejected(self):
        stats = Stats()
        stats.add(sample(1, size=0, valid=False))
        self.assertNotIn("saved", summary(stats))
        self.assertTrue(stats.failed)


if __name__ == "__main__":
    unittest.main()
