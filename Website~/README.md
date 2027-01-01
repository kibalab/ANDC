# ANDC developer manual

This is a [Tora](https://tora.kiba.red/) project. Use Tora CLI 0.15.0 from the repository root. Unity ignores the `Website~` directory.

```sh
tora dev Website~ --port 4595
```

Preview the [English manual](http://127.0.0.1:4595/), [한국어 문서](http://127.0.0.1:4595/ko/) or [日本語ドキュメント](http://127.0.0.1:4595/ja/). The developer server binds to loopback.

## Edit and review

Keep page IDs, section anchors, examples and navigation order aligned across `docs/`, `translations/ko/` and `translations/ja/`. Use `tora edit Website~` to compare translations and review each changed page. Commit the generated `.md.tora-source` snapshots with the translation so the next review can show source changes.

## Verify and build

```sh
tora check Website~
tora translations Website~ --check
tora build Website~ --target web --out build
tora build Website~ --target help --out help
```

The web output is in `Website~/build/`. For offline access, keep `Website~/help/` together and open `index.html`. Neither local build publishes anything.

The [Pages workflow](../.github/workflows/deploy-docs.yml) checks all three languages and deploys [the public manual](https://kibalab.github.io/ANDC/) when `Website~/` or the workflow changes on `main`. To redeploy without changing files, run **Deploy ANDC documentation** on `main` in GitHub Actions. This does not publish a package release.

For example changes, install the tag in [Your first packet](docs/quickstart.md) in a clean Unity project. Run `ChannelLoopback` in Play Mode, compare the packet sizes in [Block selection](docs/compression.md), and check the [shader example](docs/shaders.md) against the same 64 decoded values.
