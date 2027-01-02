import struct
import sys
import tempfile
import unittest
from contextlib import redirect_stdout, redirect_stderr
from io import StringIO
from pathlib import Path
from unittest.mock import patch

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Packages/com.kibalab.andc/Tools~"))
from channels import estimate, fit


class ChannelTests(unittest.TestCase):
    def test_heldout_repetition_and_independent_channels(self):
        rng = np.random.default_rng(2027)
        repeated = np.tile(rng.random((400, 4), dtype=np.float32), (1, 32))
        model = fit(repeated[:200], 36)
        sizes, fallbacks = estimate(model, repeated[200:], .002)
        self.assertEqual(fallbacks, 0)
        self.assertTrue((sizes == 21).all())
        independent = rng.random((200, 128), dtype=np.float32)
        sizes, fallbacks = estimate(model, independent, .002)
        self.assertEqual(fallbacks, 200)
        self.assertTrue((sizes == 141).all())

    def test_cli_holdout_never_changes_weights(self):
        from train_vectors import main
        with tempfile.TemporaryDirectory() as tmp:
            train, test, target = [Path(tmp) / name for name in ("train.npy", "test.csv", "test.andc")]
            rows = np.random.default_rng(2027).random((200, 16), dtype=np.float32)
            np.save(train, rows)
            args = ["train_vectors", train.as_posix(), target.as_posix(), "--method", "channels",
                    "--test", test.as_posix(), "--bytes", "12", "--tolerance", "0.002"]
            for data in (rows[:20] * .5, rows[:20] + (1 - rows[:20]) * .5):
                np.savetxt(test, data, delimiter=",")
                with patch.object(sys, "argv", args), redirect_stdout(StringIO()) as log:
                    main()
                self.assertIn("packed_fallbacks=", log.getvalue())
                self.assertEqual(target.read_bytes(), fit(rows, 12))
            for extra in (["--rotations"], ["--rank", "4"], ["--bytes", "7"], ["--tolerance", ".001"],
                          ["--test", train.as_posix()]):
                with patch.object(sys, "argv", args + extra), redirect_stderr(StringIO()), self.assertRaises(SystemExit):
                    main()
            for data in (rows[:, 1:], rows + 1):
                np.savetxt(test, data, delimiter=",")
                with patch.object(sys, "argv", args), redirect_stderr(StringIO()), self.assertRaises(SystemExit):
                    main()
            self.assertEqual(target.read_bytes(), fit(rows, 12))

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
        for tolerance in (.001, .01, np.nan):
            with self.assertRaises(ValueError):
                fit(np.zeros((16, 8)), 12, tolerance)
