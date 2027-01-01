# &C | Adaptive Neural Data Compression

ANDC compresses typed data for real-time Unity applications. The core package
needs neither TSMP nor the VRChat SDK. Start without a model; train a vector
predictor only when it improves measured size and error on representative data.
The dedicated AND1 and AND2 Humanoid codecs remain available.
Existing adaptive models can also use [ANDC Compact](Packages/com.kibalab.andc/Documentation~/Data.md#compact-layout)
without retraining. It requires a fixed layout and matching readers.
For a new motion capture, compare the [linear preset](Packages/com.kibalab.andc/Documentation~/Data.md#linear-rotation-models)
against your current model at the same packet budget.
Use [Bounded Compact](Packages/com.kibalab.andc/Documentation~/Data.md#bounded-compact)
when joint error must take priority over packet size. Check the return value:
a hard byte cap can reject frames.

- [ANDC: profiles, API and packet format](Packages/com.kibalab.andc/Documentation~/Data.md)
- [TSMP Compression ANDC](https://github.com/kibalab/TSMPCompression-ANDC) for TSMP Core 1.2.0 and later
- [Humanoid models: install, train and run a loopback](Packages/com.kibalab.andc/README.md)
- [ANDC measurements and reproduction](Validation~/ANDC.md)
- [Bounded motion, byte limits and model comparisons](Validation~/Hybrid.md)
- [Validation project and measurements](Validation~/README.md)

The [ANDC 0.2.0 release](https://github.com/kibalab/ANDC/releases/tag/v0.2.0)
contains `com.kibalab.andc` only. No trained models or motion captures are distributed.
Use the ZIP for the full package, including trainers, samples and documentation.

## Updating both endpoints

Install `com.kibalab.andc` for standalone use. For TSMP, install Core 1.2.0
with a codec. Core pulls in `com.kibalab.tsmp.compression.andc`, which in
turn installs ANDC. The older [manual bridge](Packages/com.kibalab.tsmp.andc/README.md)
is a separate preview and is not required by the new adapter.
Reimport the samples you use; Package Manager does
not update copies under Assets. Port local edits before replacing those copies.

Upgrade CPU readers and rebuild receiving shaders before sending joint-level
fallback packets. Existing ANDC Compact/2 models do not need retraining.

When migrating from the earlier pre-ANDC formats, both sides need the same new model
and schema. Re-export training poses, rebuild models, regenerate shader
layouts and refresh TSMP bindings for `andc.data`. Changing just the filename
does not update the binary header, fingerprint or field hash.
