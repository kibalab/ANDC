# 모델 선택과 파일 형식

## 설치하면 무엇이 들어 있나요? {#choose-model}

Unity Project 창의 **Packages**에서 ANDC 패키지 아래 **Models** 폴더(`Packages/com.kibalab.andc/Models`)를 여세요. ANDC 0.4.0에 포함된 모델 7개를 여기서 바로 끌어다 쓸 수 있습니다. Python 설치나 샘플 임포트는 필요 없습니다.

| 모델 | 형식 | 선택 기준 |
| --- | --- | --- |
| **Extended128** | AND2 | 댄스 동작에 먼저 써 보세요. Linear128보다 더 많은 클립으로 학습했습니다. |
| **Linear128** | AND2 | 같은 동작에서 Extended128과 비교할 기준 모델입니다. |
| **Calibrated128** | AND2 | 손발 위치가 중요할 때 Extended128과 위치 오차, 최대 패킷 크기를 비교하세요. |
| **Dance64** | AND1 | 잠재값 64바이트를 포함해 패킷이 96바이트로 고정됩니다. **Compact Layout**을 끄세요. |
| **Lights** | ANDV | 여러 채널이 부드러운 파형을 따라 함께 변하는 조명 밝기 128개에 맞습니다. |
| **RepeatedLights** | ANDV | 제어값 8개가 같은 순서로 16번 반복되는 입력입니다. [128개 값 예제](#connect-vector-model)에 사용합니다. |
| **Shapes** | ANDV | 서로 연관된 제어값 64개의 변화 패턴을 학습했습니다. ARKit 51채널과는 맞지 않습니다. |

[Local Loopback](poses.md#bind-two-rigs)에서는 두 리그의 **Model**에 같은 포즈 메인 에셋을 지정합니다. 포즈 모델 4종 모두 Hips 외에 Upper Chest, 양발의 발가락과 모든 손가락 관절을 포함한 본 51개가 매핑되어 있어야 합니다. 눈과 턱은 필요 없습니다. 빠진 본이 있다면 Avatar 매핑을 수정하거나 [리그에 맞춰 학습](training.md#learn-a-humanoid-pose)하세요. 캐릭터와 애니메이션 클립은 제공하지 않습니다.

이름의 `128`은 AND2 전용 버퍼 크기(바이트)입니다. Compact 패킷의 상한이 아닙니다. 관절 각도 오차를 제한하려면 양쪽에서 **Compact Layout**과 **Bounded Error**를 켜세요. 바이트 제한을 정하기 전에 [Profile Analyzer](training.md#compare-pose-models)로 같은 클립에서 세 모델을 비교하세요. [댄스 검증 결과](https://github.com/kibalab/ANDC/blob/v0.4.0/Validation~/Hybrid.md)

숫자 모델 3종은 0~1 범위의 합성 데이터로 학습했습니다. 채널 수가 같아도 값의 패턴이 다르면 압축에 도움이 되지 않을 수 있습니다. [Data Loopback](quickstart.md#data-loopback)은 모델 없이도 동작합니다.

## 어떤 파일을 써야 하나요? {#model-formats}

`AND1`, `AND2`, `ANDV`는 `.andc` 파일의 첫 4바이트에 적힌 형식 이름입니다. 프리셋이나 패킷 버전이 아닙니다. [0.4.0 임포터](https://github.com/kibalab/ANDC/blob/v0.4.0/Packages/com.kibalab.andc/Editor/ModelImporter.cs)는 `AND3`를 지원하지 않습니다. `ANDP`는 모델이 아니라 학습에 쓰는 녹화 데이터입니다.

| 입력 | 파일 형식 | Unity에서 연결할 곳 |
| --- | --- | --- |
| 본이 매핑된 휴머노이드 | 가변 정밀도 `AND2` | `ANDCHumanoid`의 **Model**에 메인 에셋인 `ANDCModel`을 지정합니다. 전용 포맷과 두 Compact 레이아웃을 모두 지원합니다. |
| 기존 고정 길이 포즈 스트림 | `AND1` | 같은 **Model** 필드에 넣고 **Compact Layout**을 끕니다. 벡터 하위 에셋은 없습니다. |
| Float, Vector2, Vector3 배열 | 숫자용 `ANDV` | 배열 필드의 **Vector Model**에 `ANDCVectorModel`을 지정합니다. 학습할 때와 같은 열을 같은 순서로 넣습니다. |
| 관절 회전 배열 | [회전용 `ANDV`](training.md#learn-a-vector-block)(`--rotations`) 또는 `AND2`의 벡터 하위 에셋 | `QuaternionArray`의 **Vector Model**에 지정합니다. 학습 순서대로 회전을 넣으세요. `ANDV`에는 본 ID가 없습니다. |

직접 만든 `.andc` 파일은 `Assets`에 넣으세요. 송수신 프로젝트가 다르면 같은 파일을 각각 배포합니다. 한 프로젝트 안에서 **Local Loopback**을 쓸 때는 두 컴포넌트에 **동일한 에셋 하나**를 지정합니다.

[포즈 예제](training.md#learn-a-humanoid-pose)에서 만든 `Performer.andc`를 Project 창에서 펼쳐 보세요. `ANDCHumanoid`에는 **Performer**를 지정하고 **Format**, **Model ID**, **Joints**를 확인합니다. 관절 배열만 보낼 때는 **Performer Vector**를 선택합니다. 별도 `ANDV` 파일은 `ANDCVectorModel.Rotations`가 `true`이면 회전용, `false`이면 숫자용입니다.

## 숫자 모델 연결하기 {#connect-vector-model}

**Assets > Create > ANDC > Data Profile**로 프로필을 만듭니다. 이 예제에서는 패키지의 `RepeatedLights.andc`를 씁니다.

1. **Decoder Target**을 `Gpu` 또는 `Cpu`로 바꾸고 **Compact Layout**은 꺼 둡니다. 기본값 `Portable`에서는 **Vector Model**이 보이지 않고 이전에 지정한 모델도 사용하지 않습니다.
2. **Fields**의 첫 항목을 펼칩니다. **Type**은 **Float 32 Array**, **Max Elements**는 128, **Compression**은 **Error Bounded**로 설정합니다.
3. **Minimum**은 0, **Maximum**은 1, **Max Error / Component**는 0.002로 지정합니다. **RepeatedLights**를 **Vector Model**에 끌어 놓고 **Schema ID**가 바뀌는지 확인하세요. 이 테스트에는 프로필 하나만 필요합니다. 수신기를 연결할 때는 양쪽 ID가 일치해야 합니다.

C#에서 필드를 직접 구성하는 대신 [`profile.CreateSchema()`](schema.md#define-the-shared-contract)를 호출합니다. 모델과 필드 설정 외에 **Decoder Target**도 맞추세요. `Cpu`와 `Gpu`는 서로 다른 스키마 ID를 만듭니다.

### 인코더가 모델을 사용했나요? {#check-prediction}

아래 코드를 `CheckLevels.cs`로 만들어 GameObject에 붙이고 **Profile**에 위에서 만든 프로필을 지정하세요. 재생하면 0번 필드에 값 128개를 넣고 블록 하나를 측정합니다.

```csharp
using K13A.ANDC;
using UnityEngine;

public sealed class CheckLevels : MonoBehaviour
{
    public ANDCProfile profile;

    void Start()
    {
        var schema = profile.CreateSchema();
        var frame = new ANDCFrame(schema);
        var stats = new ANDCAnalyzer(schema);
        var levels = new float[128];
        for (int i = 0; i < levels.Length; i++)
            levels[i] = (i % 8) / 7f;

        if (!frame.TrySetArray(0, levels) || !stats.Measure(frame))
        {
            Debug.LogError("Check the first field and its capacity.");
            return;
        }

        Debug.Log($"Neural blocks: {stats[0].Blocks(BlockMode.Neural)}");
    }
}
```

`RepeatedLights.andc`를 연결하면 `Neural blocks: 1`이 나옵니다. 재생을 멈추고 **Vector Model**을 비운 뒤 다시 실행하면 `Neural blocks: 0`이 나옵니다. 0은 패킷 실패를 뜻하지 않습니다. 값이 128개 미만이면 예측을 건너뛰고, 128개여도 [더 작은 표현](compression.md)을 선택할 수 있습니다.

## 예측 과정 {#prediction}

`.andc` 파일은 송수신 양쪽이 공유하는 파라미터를 담습니다. 학습에는 여러 샘플이 필요하지만 예측에는 현재 입력 하나만 씁니다. Player에는 이전 샘플이나 Python이 필요하지 않습니다.

```mermaid
flowchart TD
    Encode["인코더 [1, x]"] --> Quantize["양자화"]
    Quantize -->|잠재 벡터 바이트| Unpack["잠재 벡터 z 복원"]
    Unpack --> Decode["디코더 [1, z, z*z]"]
    Decode --> Prediction["예측값"]
```

1. 수치는 학습 순서대로 넣습니다. 회전은 관절마다 `Quaternion.Inverse(reference) * localRotation.normalized`를 계산합니다. 상대 쿼터니언 `(v,w)` 중 `w >= 0`인 표현을 택해 `4v / (1+w)`로 바꿉니다. 관절마다 특징 3개가 됩니다. 기준에서 180° 가까이 회전하면 표현이 불연속적으로 바뀔 수 있습니다.
2. 아핀 변환으로 잠재 값 K개를 얻습니다. AND2·ANDV는 4개마다 비트 수(2~12)를, 최대 16개마다 스케일을 공유합니다. 비트 수는 모델에 있고 지수는 매번 전송합니다. AND1은 tanh 출력을 바이트로 양자화합니다.
3. 디코더는 `z`와 원소별 제곱을 조합합니다. 선형 모델의 제곱 항은 모두 0이라 해당 계산을 생략할 수 있습니다. 인코더는 **양자화 후** 복원값을 평가합니다. 보정 추가·대체 전송·거부 여부는 [패킷 정책](architecture.md#formats)이 결정합니다. 학습 손실만으로 오차 상한을 보장할 수는 없습니다.

## 바이너리 배치 {#files}

리틀 엔디언이며 매직은 ASCII 4바이트입니다. J는 Hips를 제외한 매핑 관절 수, N은 특징 수, K는 잠재 차원입니다. 쿼터니언은 xyzw 순서의 Float32 네 개입니다.

표의 행 순서는 파일에 기록되는 순서입니다. `u8`과 `u32`는 각각 1바이트와 4바이트 부호 없는 정수이며 `quat`는 16바이트입니다.

### ANDP {#andp}

모델이 아닌 학습용 캡처입니다. 헤더와 본 ID는 한 번만 기록합니다. 이후 프레임마다 같은 본 순서로 `localRotation` 배열이 하나씩 이어집니다.

| 필드 | 형식 (크기) |
| --- | --- |
| 매직 | `ANDP` (4 B) |
| `J` | `u32` (4 B) |
| `boneId` | `u8[J]` (J B) |
| `localRotation` | `quat[J]` (16 × J B) |

### ANDV {#andv}

수치 모델(`rotations = 0`)은 `width` 바로 뒤에 행렬을 저장합니다. 회전 모델(`rotations = 1`)은 그 사이에 특징 3개당 기준 쿼터니언 하나를 저장합니다.

| 필드 | 형식 |
| --- | --- |
| 매직 | `ANDV` |
| `N` | `u32` |
| `K` | `u32` |
| `rotations` | `u32` |
| `width` | `u8[K/4]` |
| `reference` | `quat[N/3]` (회전만) |
| [행렬](#matrices) | `Float32` |

### AND1 / AND2 {#and1-and2}

열 제목은 각 파일의 첫 4바이트입니다. 두 포즈 모델 모두 `N = 3J`입니다. AND2에만 보정 개수 한도와 비트 수가 들어갑니다. 대시는 해당 필드가 공간을 차지하지 않는다는 뜻입니다.

| AND1 | AND2 |
| --- | --- |
| `J` (u32) | `J` (u32) |
| `K` (u32) | `K` (u32) |
| `boneId` (u8[J]) | `boneId` (u8[J]) |
| - | `maxCorrections` (u8) |
| - | `width` (u8[K/4]) |
| `reference` (quat[J]) | `reference` (quat[J]) |
| [행렬](#matrices) | [행렬](#matrices) |

### 행렬 {#matrices}

ANDV, AND1, AND2 모두 인코더 행렬 다음에 디코더 행렬을 저장합니다. 두 행렬은 행 우선 Float32이며 각 행의 첫 값은 편향입니다. 행렬은 미리 공유하는 모델 데이터로 [패킷](packets.md)에는 포함되지 않습니다.

| 행렬 | 행 수 × 열 수 |
| --- | --- |
| 인코더 | K × (N + 1) |
| 디코더 | N × (2K + 1) |

## 모델 자동 선택 {#model-selection}

단일 Compact/2 스키마에 `WithAlternatives`로 형태와 의미가 같은 다른 모델을 1~3개 추가합니다. 채널과 관절 순서는 직접 확인하세요. 양쪽에 모든 후보가 필요합니다. GPU 레이아웃을 다시 만들고 같은 버전의 셰이더 인클루드를 사용하세요.

`primary`, `second`, `third`는 서로 다른 AND2 에셋(`ANDCModel`)입니다. `using K13A.ANDC;`와 `using UnityEngine;`를 추가하고 한 번 초기화합니다. CPU에서만 읽을 때는 마지막 줄을 생략하고, 레이아웃 텍스처를 만들었다면 종료 시 파괴하세요.

첫 모델의 기준 포즈를 256 B 한도로 보냅니다. 양쪽 후보 순서가 같으므로 로그의 두 인덱스가 일치해야 합니다.

```csharp
var schema = ANDCSchema.BoundedPose(primary.VectorModel, .25f)
    .WithAlternatives(second.VectorModel, third.VectorModel);
var tx = new ANDCStream(schema) { SelectionInterval = 30 };
var rx = new ANDCStream(schema);
var input = new ANDCFrame(schema);
var output = new ANDCFrame(schema);
var joints = new Quaternion[primary.JointCount];
for (int i = 0; i < joints.Length; i++)
    joints[i] = primary.Reference(i);

var packet = new byte[256];
if (!input.TrySet(0, Vector3.up) ||
    !input.TrySet(1, Quaternion.identity) ||
    !input.TrySetArray(2, joints) ||
    !tx.TryEncode(input, packet, 0, packet.Length, out int size) ||
    !rx.TryDecode(packet, size, output))
    throw new System.InvalidOperationException("Pose round trip failed");

Debug.Log($"Candidate {tx.LastCandidate} -> {rx.LastCandidate}, {size} B");
var layout = ANDCShaderLayout.Create(schema);
```

기본 간격 1은 예산에 맞는 인코딩 중 가장 작은 것을 고릅니다. 크기가 같으면 앞의 모델을 택합니다. 간격을 늘리면 선택한 모델을 재사용하되 예산을 넘기면 즉시 다시 고릅니다. CPU 비용을 줄일 수 있지만 최대 크기가 커질 수 있습니다. 실제 상한은 `TryEncode`로 지정하세요. 모든 후보의 초기 `QuantizeCorrections` 설정은 첫 번째 모델을 따릅니다.

`LastCandidate`는 성공 후 해당 환경에서 선택된 0부터 시작하는 인덱스입니다. `schema.Candidate(i).Fingerprint`는 해당 후보 스키마, `schema.Fingerprint`는 첫 번째 스키마의 지문입니다. 추가 식별 바이트나 이전 패킷 없이 지문으로 구분하므로 수신 측 목록 순서는 달라도 됩니다. 단일 모델 수신기는 다른 모델의 패킷을 읽지 못합니다.

## Unity API {#unity}

- `ANDCVectorModel`: `Features`, `Rotations`, `InputBytes`, `LatentSize`, `LatentBytes`, `IsLinear`, `Fingerprint`. `LatentSize`는 값 개수이고 `LatentBytes`에는 보정과 패킷 부가 정보가 포함되지 않습니다.
- `ANDCModel`: `JointCount` 미만의 인덱스로 `Joint(i)`, `Reference(i)`를 조회합니다. `PacketSize`는 전용 버퍼 크기이고 `BasePacketSize`는 보정 슬롯을 제외합니다. Compact에서는 AND2의 `VectorModel`과 스키마의 크기를 사용합니다.
- `ANDCHumanoid`: 리그 교체 후 `Bind()`를 호출합니다. `MaxPacketSize`를 할당하고 `TryEncode(buffer, out length)`에서 받은 길이를 `TryApply(buffer, length)`에 넘깁니다. `LastEncodedBytes`와 `RejectedFrames`를 확인합니다. [리그 예제](poses.md)
