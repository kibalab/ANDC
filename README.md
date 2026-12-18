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
- [Optional TSMP and UdonSharp integration](Packages/com.kibalab.tsmp.andc/README.md)
- [Humanoid models: install, train and run a loopback](Packages/com.kibalab.andc/README.md)
- [ANDC measurements and reproduction](Validation~/ANDC.md)
- [Bounded motion, byte limits and model comparisons](Validation~/Hybrid.md)
- [Validation project and measurements](Validation~/README.md)

Both packages are previews. No trained models or motion captures are distributed.

## Updating both endpoints

Replace the previous package entries with `com.kibalab.andc` and, for TSMP,
`com.kibalab.tsmp.andc`. Update assembly references and imports to `K13A.ANDC`
and `K13A.TSMP.ANDC`. Reimport the samples you use; Package Manager does
not update copies under Assets. Port local edits before replacing those copies.

This is a wire and model format change. Both sides need the same new model
and schema. Re-export training poses, rebuild models, regenerate shader
layouts and refresh TSMP bindings for `andc.data`. Changing just the filename
does not update the binary header, fingerprint or field hash.
