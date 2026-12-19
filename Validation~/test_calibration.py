import sys
import unittest
from pathlib import Path

import torch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Packages/com.kibalab.andc/Tools~"))
from adaptive import AdaptiveAutoencoder


class CalibrationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        torch.set_num_threads(2)
        generator = torch.Generator().manual_seed(178)
        cls.poses = torch.randn(256, 30, generator=generator) * torch.logspace(0, -2, 30)

    def test_projection_and_packet_budget(self):
        for rank in (4, 16, 20):
            with self.subTest(rank=rank):
                baseline = AdaptiveAutoencoder(self.poses, 64, 1, rank, linear=True)
                model = AdaptiveAutoencoder(self.poses, 64, 1, rank, linear=True, calibration_steps=10)
                self.assertLessEqual(model.base_bytes + 4, 64)
                self.assertEqual(model.encoder.out_features, rank)
                self.assertEqual(model.decoder.weight[:, rank:].count_nonzero().item(), 0)
                projection = model.decoder.weight[:, :rank] @ model.encoder.weight
                original = baseline.decoder.weight[:, :rank] @ baseline.encoder.weight
                torch.testing.assert_close(projection, original, atol=2e-6, rtol=1e-5)
                self.assertTrue(torch.isfinite(model(self.poses)).all())

    def test_calibration_is_repeatable(self):
        a = AdaptiveAutoencoder(self.poses, 64, 1, linear=True, calibration_steps=10)
        b = AdaptiveAutoencoder(self.poses, 64, 1, linear=True, calibration_steps=10)
        self.assertEqual(a.layout, b.layout)
        torch.testing.assert_close(a.state_dict(), b.state_dict(), rtol=0, atol=0)

    def test_reject_incompatible_settings(self):
        with self.assertRaises(ValueError):
            AdaptiveAutoencoder(self.poses, 64, 1, calibration_steps=1)
        with self.assertRaises(ValueError):
            AdaptiveAutoencoder(self.poses, 64, 1, linear=True, calibration_steps=-1)

    def test_budget_calibration(self):
        options = dict(linear=True, calibration_steps=8, budget_angle=.25)
        base = AdaptiveAutoencoder(self.poses, 64, 1, linear=True)
        model = AdaptiveAutoencoder(self.poses, 64, 1, **options)
        repeat = AdaptiveAutoencoder(self.poses, 64, 1, **options)
        self.assertEqual(base.layout, model.layout)
        torch.testing.assert_close(model.state_dict(), repeat.state_dict(), rtol=0, atol=0)
        k = model.encoder.out_features
        torch.testing.assert_close(model.decoder.weight[:, :k] @ model.encoder.weight,
                                   base.decoder.weight[:, :k] @ base.encoder.weight, atol=2e-6, rtol=1e-5)
        self.assertEqual(model.decoder.weight[:, k:].count_nonzero().item(), 0)
        self.assertTrue(torch.isfinite(model(self.poses)).all())
        for angle in (.00025, float("nan"), 181):
            with self.assertRaises(ValueError):
                AdaptiveAutoencoder(self.poses, 64, 1, linear=True, calibration_steps=1, budget_angle=angle)


if __name__ == "__main__":
    unittest.main()
