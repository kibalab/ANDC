# TNMC | Trans Neural Motion Compression

TNMC3 compresses typed data for real-time Unity applications. The core package
needs neither TSMP nor the VRChat SDK. Start without a model; train a vector
predictor only when it improves measured size and error on representative data.
The dedicated TNMC1 and TNMC2 Humanoid codecs remain available.
Existing adaptive models can also use [TNMC3 Compact](Packages/com.kibalab.tnmc/Documentation~/Data.md#compact-layout)
without retraining. It requires a fixed layout and matching readers.
For a new motion capture, compare the [linear preset](Packages/com.kibalab.tnmc/Documentation~/Data.md#linear-rotation-models)
against your current model at the same packet budget.
Use [Bounded Compact](Packages/com.kibalab.tnmc/Documentation~/Data.md#bounded-compact)
when joint error must take priority over packet size. Check the return value:
a hard byte cap can reject frames.

- [TNMC3: profiles, API and packet format](Packages/com.kibalab.tnmc/Documentation~/Data.md)
- [Optional TSMP and UdonSharp integration](Packages/com.kibalab.tsmp.tnmc/README.md)
- [Humanoid models: install, train and run a loopback](Packages/com.kibalab.tnmc/README.md)
- [TNMC3 measurements and reproduction](Validation~/TNMC3.md)
- [Bounded motion, byte limits and model comparisons](Validation~/Hybrid.md)
- [Validation project and measurements](Validation~/README.md)

Both packages are previews. No trained models or motion captures are distributed.
