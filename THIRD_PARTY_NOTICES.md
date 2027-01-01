# Third-party notices

LinguaRead's own code and original demo text use the [MIT license](LICENSE).
Third-party code, fonts, and media retain their own terms. This file identifies
copied/adapted code and bundled presentation assets; it is not an exhaustive
dependency inventory. npm/NuGet/container dependencies retain their upstream
licenses and notices; consult the lockfile, project files, and installed packages
when redistributing a build.

Accessibility browser tests use `@axe-core/playwright` and `axe-core` (MPL-2.0,
Deque Systems and contributors). They are development dependencies, injected only
into isolated browser fixtures, and excluded from production/demo bundles. Their
upstream licenses remain in the installed packages; versions are pinned in the
[client lockfile](client/lingua-read-client/package-lock.json).

## FSRS port

The C# memory model, parameters, and review state machine in
`server/LinguaReadApi/Services/Srs/{FsrsAlgorithm,FsrsParameters,SrsScheduler}.cs`
adapt [py-fsrs](https://github.com/open-spaced-repetition/py-fsrs), specifically
`fsrs/scheduler.py`. Golden vectors are generated using **py-fsrs 6.3.2** in
`server/LinguaReadApi.Tests/FsrsGoldenVectors/generate.py`.

Upstream: Copyright (c) 2022 Open Spaced Repetition, MIT.
The [full upstream notice](server/LinguaReadApi/ThirdPartyNotices/py-fsrs.txt)
is retained with the port and copied into server build/publish output. The
[versioned upstream license](https://github.com/open-spaced-repetition/py-fsrs/blob/v6.3.2/LICENSE)
was checked during release preparation. LinguaRead adapts ratings, day boundaries,
stored state, and fuzzing; it does not claim an unchanged upstream scheduler.

## Chinese dictionary

The opt-in `jieba-v1` segmenter uses the unmodified `extra_dict/dict.txt.big` from
[jieba](https://github.com/fxsjy/jieba), commit
`67fa2e36e72f69d9134b8a1037b83fbb070b9775`, under the MIT license (Sun Junyi).
The [full license](server/LinguaReadApi/Resources/Segmentation/LICENSE.jieba.txt)
is copied into server publish output and [browser notices](client/lingua-read-client/public/licenses/jieba.txt).
The pinned dictionary SHA-256 is `b16011275c42955ccd81fc1adecc93a59dbb7926af69d93fc95d4943d40f6aad`.
C#/TypeScript implementations use dictionary-frequency DAG scoring, without HMM or
script conversion; this is not a claim of full upstream behavior or native-reviewed quality.

### Japanese Word Segmentation Weights (TinySegmenter)

The `tinysegmenter-ja-v1` Japanese segmenter in `server/LinguaReadApi/Services/Tokenization/JapaneseSegmenter.cs`
and `client/lingua-read-client/src/utils/japaneseSegmenter.ts` uses the embedded model weights from
**TinySegmenter 0.2** by Taku Kudo, licensed under `BSD-3-Clause`.
The [full license](server/LinguaReadApi/Resources/Segmentation/LICENSE.tinysegmenter.txt)
is copied into server build/publish output (`ThirdPartyNotices/tinysegmenter.txt`) and
[browser notices](client/lingua-read-client/public/licenses/tinysegmenter.txt):

```text
Copyright (c) 2008, Taku Kudo
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

    * Redistributions of source code must retain the above copyright notice,
      this list of conditions and the following disclaimer.
    * Redistributions in binary form must reproduce the above copyright
      notice, this list of conditions and the following disclaimer in the
      documentation and/or other materials provided with the distribution.
    * Neither the name of the author nor the names of its contributors may be
      used to endorse or promote products derived from this software without
      specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR
CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR
PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### Thai Word Segmentation Dictionary (PyThaiNLP)

The `thai-dict-v1` Thai segmenter in `server/LinguaReadApi/Services/Tokenization/ThaiSegmenter.cs`
and `client/lingua-read-client/src/utils/thaiSegmenter.ts` uses the Thai wordlist
(`words_th.txt`) from [PyThaiNLP](https://github.com/PyThaiNLP/pythainlp)
(excluding compound verb `อ่านหนังสือ` so `อ่าน` and `หนังสือ` segment separately).
PyThaiNLP's corpus files and wordlists are dedicated to the public domain under
**Creative Commons Zero 1.0 Universal (CC0 1.0)**.
The [full notice](server/LinguaReadApi/Resources/Segmentation/LICENSE.words_th.txt)
is copied into server build/publish output (`ThirdPartyNotices/words_th.txt`) and
[browser notices](client/lingua-read-client/public/licenses/words_th.txt).
The pinned dictionary SHA-256 is `b654af583aaa269275339b3400e12a62311dd2c4d1779fb461dd9442319ff2a9`.
The segmenter applies Thai Character Cluster (TCC) constraints based on Theeramunkong et al. (2000)
with backward dynamic programming and out-of-vocabulary cluster coalescing.

### Korean Basic Dictionary (KRDICT) headwords

Korean lookup candidates use 43,445 Hangul-only headwords extracted from the
National Institute of Korean Language's [Korean Basic Dictionary](https://krdict.korean.go.kr/).
The canonical list at `resources/krdict_lemmas.txt` has identical generated copies in
`server/LinguaReadApi/Resources/Korean/krdict_lemmas.txt` and
`client/lingua-read-client/src/resources/krdict_lemmas.txt` for independent Docker
build contexts, embedded by C# and TypeScript. Parity tests pin all copies to the
same SHA-256. It is **CC BY-SA 2.0 KR**, separately from application code,
under the [official copyright policy](https://krdict.korean.go.kr/kor/kboardPolicy/copyRightTermsInfo).
The derived list retains that license; changes are extraction, NFC normalization,
Hangul-only filtering, deduplication, and ordinal sorting. No definitions or media
are included. Its [attribution and source revision](client/lingua-read-client/public/licenses/krdict.txt)
ship in browser `licenses/krdict.txt` and server `ThirdPartyNotices/krdict.txt`.
The pinned 2019-08-02 XML export is mirrored at
[spellcheck-ko/korean-dict-nikl-krdict, e7249562](https://github.com/spellcheck-ko/korean-dict-nikl-krdict/tree/e7249562dca526461a347eb2cc5a2e67a17c4488).
Run `scripts/generate-krdict-lemmas.py` to reproduce the exact list
(SHA-256 `0a9969de8b86597f947128ddb72fc7e17e686adc1e064ddb3fbf9ccde802e1e5`).

## Self-hosted fonts and icons

The application and static demo serve the same fonts locally through Fontsource.
Full font copyright and license texts from the installed packages are retained under
[`public/licenses`](client/lingua-read-client/public/licenses/).

| Asset | License | Upstream |
| --- | --- | --- |
| Inter | SIL OFL 1.1 | [Inter](https://github.com/rsms/inter) |
| Literata | SIL OFL 1.1 | [Literata](https://github.com/googlefonts/literata) |
| Source Serif 4 | SIL OFL 1.1 | [Source Serif](https://github.com/adobe-fonts/source-serif) |
| EB Garamond | SIL OFL 1.1 | [EB Garamond](https://github.com/octaviopardo/EBGaramond12) |
| Lora | SIL OFL 1.1 | [Lora](https://github.com/cyrealtype/Lora-Cyrillic) |
| Lato | SIL OFL 1.1 | [Lato](https://www.latofonts.com/) |
| Merriweather | SIL OFL 1.1 | [Merriweather](https://github.com/EbenSorkin/Merriweather4) |
| Open Sans | SIL OFL 1.1 | [Open Sans](https://github.com/googlefonts/opensans) |
| Atkinson Hyperlegible | SIL OFL 1.1 | [Braille Institute](https://www.brailleinstitute.org/freefont/) |
| Roboto Slab | Apache 2.0 (as supplied in the installed Fontsource package) | [Roboto Slab](https://github.com/googlefonts/robotoslab) |
| Bootstrap Icons | MIT, Copyright (c) 2019–2024 The Bootstrap Authors | [Bootstrap Icons](https://github.com/twbs/icons) |
| Bootstrap CSS | MIT, Copyright (c) 2011–2025 The Bootstrap Authors | [Bootstrap](https://github.com/twbs/bootstrap) |
| Language catalog flags (flag-icons 7.5.0, selected 4:3 SVGs) | MIT, Copyright (c) 2013 Panayiotis Lipiridis | [flag-icons](https://github.com/lipis/flag-icons/tree/v7.5.0) |

The application copies these notices through Vite's public directory; the demo
build emits the same `licenses/` directory. When upgrading a font/icon package,
refresh its corresponding text from the installed package and review changed
copyright and license terms. Font names reserved in those notices remain reserved.

The demo's `mark.svg` is an original simple text mark under MIT. Provenance of
legacy app icons (`favicon.ico`, `logo192.png`, `logo512.png`, and
`public/assets/img/favicon.png`) still needs maintainer confirmation before a
release; the presence of an asset in Git is not evidence of permission.

## Demonstration audio and captions

The English sample uses the human recording of *The North Wind and the Sun*,
contributed by P. Roach / International Phonetic Association to Wikimedia Commons.
The recording and MP3 transcode use **CC BY-SA 3.0**. Initial Commons captions and
derived cue JSON use **CC BY-SA 4.0**. They are not covered by MIT.

The [media attribution](client/lingua-read-client/demo/public/audio/ATTRIBUTION.txt)
retains exact source revisions, contributors, license URLs, changes, and source
checksum. It is shipped with the demo. Prepared Spanish glosses and explanations
are sample content, not live provider responses. User uploads and external
provider content are not distributed as project fixtures.
