# 모델 구조와 파일 형식

`.andc` 파일은 양쪽이 공유하는 파라미터를 담습니다. 학습에는 여러 샘플이 필요하지만 추론에는 현재 입력 하나만 필요합니다. Player에서 이전 샘플이나 Python 런타임은 필요하지 않습니다. [학습과 임포트](training.md)

## 예측 과정 {#prediction}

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
