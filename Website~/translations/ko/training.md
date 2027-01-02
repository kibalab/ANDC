# 데이터 준비와 모델 학습

`.andc` 파일을 받았다면 다시 학습할 필요 없이 [형식을 확인하고 Unity에 연결](models.md#model-formats)하세요. 아래의 `Levels.andc`와 `Performer.andc`는 패키지에 있는 에셋이 아니라 학습 명령으로 만드는 파일입니다.

## 학습 폴더 준비하기 {#setup}

**ANDC 0.4.0:** `Levels.andc`나 `Performer.andc`를 만들 때는 Unity에 설치한 패키지를 그대로 씁니다. 쓰기 가능한 새 작업 폴더를 만들고 [0.4.0 패키지 ZIP](https://github.com/kibalab/ANDC/releases/download/v0.4.0/com.kibalab.andc-0.4.0.zip)을 그 안의 `Packages/com.kibalab.andc/`에 풉니다. `Packages/com.kibalab.andc/Tools~/` 아래에 `train.py`와 `train_vectors.py`가 있는지 확인하세요. 명령은 `Packages/`가 **보이는 작업 폴더**에서 실행합니다. Unity 패키지 캐시에서 실행하지 마세요. 예제는 같은 이름의 파일을 덮어씁니다.

Unity에서 **ANDC > Profile Analyzer**를 사용하려면 [ANDC 0.4.0](quickstart.md)을 설치하세요. 같은 버전의 `Tools~/channels.py`가 `--method channels` 학습을 담당합니다.

Python 3.10 가상 환경을 활성화하고 CPU에서 검증한 버전으로 NumPy와 PyTorch를 설치합니다.

```sh
python -m pip install numpy==1.26.4 torch==2.11.0
python -c "import numpy, torch; print(numpy.__version__, torch.__version__)"
```

출력이 `1.26.4 2.11.0`으로 시작하는지 확인하세요. PyTorch 빌드에 따라 `+cpu`나 `+cu128` 같은 접미사가 붙습니다.

## 벡터 블록 학습 {#learn-a-vector-block}

[학습 폴더와 Python 환경](#setup)을 먼저 준비하세요.

헤더 없는 CSV 또는 2차원 숫자 `.npy` 파일을 씁니다. 한 행은 한 시점의 유한한 값 4~1,024개입니다. 두 기록의 열 순서와 단위를 맞추세요. 신경망 학습에는 시간에 따라 달라지는 값이 필요합니다.

테스트하려면 학습 폴더에 `make_levels.py`를 만듭니다. 한 행 안에서 제어값 8개를 16번 반복해 채널 간 연관성을 만들었습니다. 압축 성능을 평가하려면 이 합성 입력 대신 별도로 녹화한 두 자료를 사용하세요.

```python
import numpy as np

for split, seed in (("train", 13), ("holdout", 29)):
    rng = np.random.default_rng(seed)
    rows = rng.random((256, 8))
    levels = np.tile(rows, (1, 16))
    np.savetxt(split + ".csv", levels, delimiter=",", fmt="%.7f")
```

```sh
python make_levels.py
python Packages/com.kibalab.andc/Tools~/train_vectors.py train.csv Levels.andc --test holdout.csv --bytes 32 --tolerance 0.002
```

`Levels.andc`가 생성되고 `ANDV inputs=128`과 `frames=256`이 출력됩니다. 표시한 추정치는 다른 표현으로 전환하기 전의 블록 본문 크기이며 전체 패킷 크기가 아닙니다.

`--bytes`는 전체 패킷이 아닌 잠재값의 예산입니다. 4~200의 4의 배수를 지정합니다. `--rank`는 4~128의 4의 배수입니다. 단위 쿼터니언 xyzw 묶음이나 동일한 구성을 가진 `.andcposes` 파일에는 `--rotations`를 추가합니다. 이때 허용 오차의 단위는 도입니다.

회전 학습에는 **행마다 회전이 최소 두 개** 필요합니다. 4열씩 묶은 8~1,024열 데이터나 매핑된 관절이 2개 이상인 `.andcposes` 파일을 사용하세요. 회전 하나의 특징은 3개로 잠재 벡터의 최소 너비 4보다 작습니다. 관절 하나만 보낼 때는 학습 없이 `Quaternion` 필드를 사용하세요.

필드 설정은 [인스펙터의 Data Profile](models.md#connect-vector-model)과 아래 C# 코드 중 **한 가지**를 선택합니다.

`Levels.andc`를 `Assets`에 넣으면 임포터가 `ANDV` 헤더를 읽어 `ANDCVectorModel`을 만듭니다. `using K13A.ANDC;`와 `using UnityEngine;`을 추가한 `MonoBehaviour`에 `public ANDCVectorModel levelsModel;` 필드를 선언하세요. 컴포넌트를 GameObject에 붙이고 인스펙터의 **Levels Model**에 에셋을 지정합니다. 아래 코드는 `Start()` 안에 넣습니다.

```csharp
var field = new ANDCField("levels", FieldType.Float32Array, 128)
{
    policy = CompressionPolicy.ErrorBounded,
    tolerance = 0.002f,
    model = levelsModel
};
var schema = new ANDCSchema(DecoderTarget.Gpu, field);
```

필드와 모델의 입력 차원이 일치해야 합니다. 128열 모델은 성분 순서가 같으면 실수 128개 또는 2차원 벡터 64개에 대응합니다. 표준 패킷에서 짧은 배열은 예측을 건너뜁니다. 배포된 인코더의 검사 기준은 학습 시 `--tolerance`가 아니라 런타임 필드의 `tolerance`입니다.

## 반복 채널 학습 {#channel-selection}

위에서 만든 `train.csv`와 `holdout.csv`를 그대로 사용합니다. 이 선형 예측기는 각 출력을 선택한 채널 하나 또는 자주 등장한 값으로 표현합니다. 반복되는 조명 큐에 적합한지 시험하고, 연속 페이드에서는 같은 평가 자료로 신경망과 비교하세요.

```sh
python Packages/com.kibalab.andc/Tools~/train_vectors.py train.csv CueChannels.andc --method channels --test holdout.csv --bytes 36 --tolerance 0.002
```

0~1 범위의 4~256열, 학습용 행 2개 이상, CPU, `1/510 ≤ tolerance < 1/254` 조건을 사용합니다. 학습에는 최대 4,096행을 뽑습니다. 4 B 단위로 지정하는 8~132 B 한도는 잠재값에만 적용됩니다. 이 예제는 8채널을 선택하고 잠재값 12 B에 Compact/2 공통 비용 13 B를 더해 **25 B**로 추정합니다. 고정 필드 없이 128개 값을 모두 패킹하면 141 B입니다.

같은 방법으로 `CueChannels.andc`를 임포트하고 `public ANDCVectorModel cueModel;`에 할당합니다. 표준 스키마 대신 Compact/2를 사용하려면 앞의 `Start()` 내용을 다음 코드로 바꿉니다. Q8은 숫자 보정값에만 적용합니다. 모든 수신기가 [제어값 28](packets.md#numeric-corrections)을 지원해야 합니다.

```csharp
var controls = new ANDCField("controls", FieldType.Float32Array, 128)
{
    policy = CompressionPolicy.ErrorBounded,
    tolerance = 0.002f,
    model = cueModel
};
var compact = ANDCSchema.BoundedCompact(DecoderTarget.Gpu, controls);
var sender = new ANDCStream(compact) { QuantizeCorrections = true };
```

## Unity에서 프로필 비교 {#profile-analyzer}

두 숫자 모델을 임포트합니다. 재생을 멈추고 **ANDC > Profile Analyzer**에서 **Control Csv**를 선택해 `holdout.csv`를 엽니다. **Models**에는 `Levels`, `CueChannels` 순으로 지정합니다. **Selection interval**은 30, **Max Error**는 0.002, **Packet limit (B)**는 0으로 설정하고 **Quantize Corrections**를 켠 뒤 **Analyze**를 누릅니다.

생성한 256행은 모두 통과했고 오차 위반은 없었습니다. 평균 ANDC 크기는 CueChannels 25 B, Levels 29 B, 그룹 25 B, Packed 106 B입니다. **Packed**는 모델 없는 표준 인코더로 팔레트도 선택합니다. 학습한 두 모델은 Compact/2를 사용하므로 가중치만의 효과를 비교한 값은 아닙니다.

모델은 최대 4개까지 각각 시험하며, 2개 이상이면 그룹도 시험합니다. 한도 0은 각 스키마의 최대 크기를 뜻하며 외부 프레이밍은 제한에 포함하지 않습니다. 오차 위반이 없는 설정을 우선하고 거부 건수, P99, 최대 크기, 평균 크기 순으로 비교합니다. 크기 통계에는 성공한 입력만 들어갑니다. **Export CSV**로 패킷, 프레이밍, 비교 기준 바이트를 구분할 수 있습니다.

휴머노이드 클립이나 `.andcposes`를 쓸 때는 리그와 관절 순서가 같은 모델을 비교합니다. 분석기는 Hips 위치 (0,1,0)과 항등 회전을 사용합니다. 실제 루트 이동이나 렌더링 비용은 측정하지 않습니다.

### 번들 포즈 모델 비교하기 {#compare-pose-models}

1. 재생을 멈추고 **ANDC > Profile Analyzer**를 엽니다. **Source**에서 **Humanoid Clips**를 선택하세요. **Rig**에 Humanoid Animator가 있는 루트 GameObject를, **Clips**에 길이가 0보다 큰 Humanoid 클립을 하나 이상 넣습니다.
2. **Models (up to 4)**의 크기를 3으로 설정하고 [패키지](models.md#choose-model)의 **Linear128**, **Extended128**, **Calibrated128** 메인 에셋을 넣습니다. **Max Degrees**를 0.25, **Packet limit (B)**를 0으로 두고 **Analyze**를 누릅니다.
3. 모델별 결과와 그룹 결과를 펼치세요. **Rejected / violations**가 `0 / 0`인지 확인한 뒤 **P95 / P99 / peak (B)**를 비교합니다. Hips를 고정하고 로컬 회전을 측정하므로 손발 위치 오차는 나오지 않습니다.

재생과 달리 분석할 때는 Hips 외에 매핑된 본을 **전부** 내보냅니다. 눈과 턱을 제외한 51개 관절이 정확히 일치해야 합니다. 본이 더 많다면 매핑이 일치하는 테스트용 리그를 쓰거나 해당 리그로 학습하세요. **Dance64**에는 벡터 하위 에셋이 없어 이 비교에는 쓸 수 없습니다.

## 휴머노이드 포즈 학습 {#learn-a-humanoid-pose}

아래 두 녹화 파일을 Python 명령을 실행할 [학습 폴더](#setup)에 함께 저장하세요.

**ANDC > Export Training Poses**에서 Humanoid Animator와 대표 클립을 선택합니다. `train.andcposes`를 저장하고 같은 리그의 다른 클립으로 `holdout.andcposes`를 내보냅니다. `ANDP`의 한 행에는 Hips를 제외한 관절의 로컬 회전이 정해진 순서로 들어갑니다. Hips와 루트 이동은 학습하지 않습니다.

```sh
python Packages/com.kibalab.andc/Tools~/train.py train.andcposes Performer.andc --test holdout.andcposes --packet-bytes 128 --corrections 1 --linear
```

이 명령은 적응형 `AND2` 포즈 모델을 생성합니다. 128 B는 헤더와 보정 슬롯 하나를 포함한 전용 포즈 포맷의 예산입니다. Compact 패킷의 크기 제한이 아닙니다. `Performer.andc`를 임포트하면 `ANDCModel`과 그 하위 에셋 `VectorModel`이 생성됩니다. 다음은 [리그 연결](poses.md) 단계입니다.

- `--linear`는 디코더의 제곱 항 없이 회전 기저를 구합니다. 이 옵션을 빼면 같은 예산에서 비선형 모델과 비교할 수 있습니다.
- `--linear --calibrate`는 CPU에서 기저와 계수의 배율을 조정합니다. 새 파일에 저장하고 같은 평가 데이터로 비교하세요. 추가 학습이 패킷 크기 감소를 보장하지는 않습니다.
- 이전 `AND1` 포맷이 필요하면 적응형 옵션 대신 `--latent 64`를 사용합니다. AND1은 Compact를 지원하지 않습니다.

수신측에는 **같은 출력 파일**을 배포하세요. 같은 이름으로 다시 학습하더라도 가중치는 달라질 수 있습니다. 모델을 바꾸면 스트림과 셰이더 레이아웃을 다시 만듭니다. 배포 전에는 학습에 쓰지 않은 동작의 패킷 크기, 거부 횟수, 오차를 비교하세요.
