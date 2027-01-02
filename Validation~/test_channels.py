import struct
import unittest

import numpy as np

from fit_channels import fit


class ChannelTests(unittest.TestCase):
    def test_repeated_controls_and_default(self):
        source = np.random.default_rng(13).random((512, 4), dtype=np.float32)
        rows = np.column_stack((source, source, np.ones(len(source))))
        model = fit(rows, 12)
        self.assertEqual(struct.unpack_from("<4sIII", model), (b"ANDV", 9, 4, 0))
        self.assertEqual(model[16], 8)
        weights = np.frombuffer(model, dtype="<f4", offset=17)
        encoder = weights[:40].reshape(4, 10)
        decoder = weights[40:].reshape(9, 9)
        latent = encoder[:, 0] + rows @ encoder[:, 1:].T
        actual = decoder[:, 0] + latent @ decoder[:, 1:5].T
        self.assertTrue(np.allclose(rows, actual, atol=1e-6))
        self.assertFalse(decoder[:, 5:].any())

    def test_budget_and_determinism(self):
        rows = np.random.default_rng(77).random((128, 128), dtype=np.float32)
        for limit in (8, 12, 20, 36, 76, 132):
            with self.subTest(limit=limit):
                model = fit(rows, limit)
                self.assertEqual(model, fit(rows, limit))
                k, = struct.unpack_from("<I", model, 8)
                self.assertEqual(k % 4, 0)
                self.assertLessEqual(k + (k + 15) // 16, limit)
                self.assertEqual(model[16:16 + k // 4], bytes([8] * (k // 4)))

    def test_reject_invalid_inputs(self):
        for value in (-.01, 1.1, np.nan):
            with self.assertRaises(ValueError):
                fit(np.full((16, 8), value), 12)
        for limit in (4, 9, 136):
            with self.assertRaises(ValueError):
                fit(np.zeros((16, 8)), limit)
