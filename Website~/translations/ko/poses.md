# 휴머노이드 포즈

[학습한 AND2 모델](training.md)로 Hips의 로컬 위치와 회전, Hips 이외에 매핑된 각 관절의 로컬 회전을 압축합니다. 캐릭터의 씬 루트, 스케일, 블렌드셰이프, 제약 조건은 이 포즈에 포함되지 않습니다. 필요하면 별도 스키마로 전송합니다.

## 리그 두 개 연결하기 {#bind-two-rigs}

1. **Package Manager > ANDC > Samples**에서 **Local Loopback**을 가져옵니다. 같은 Humanoid 리그를 두 개 배치합니다. 로컬 축, 계층, 신체 비율이 일치해야 합니다. **Optimize Game Objects** 때문에 본이 보이지 않으면 필요한 본을 노출하세요.
2. 각 Animator 루트에 `ANDCHumanoid`를 추가하고 같은 모델을 지정합니다. 원본만 애니메이션을 재생합니다. 수신측 Animator가 같은 본에 값을 쓰면 복원한 포즈가 덮어써질 수 있습니다.
3. 두 컴포넌트에서 같은 레이아웃을 선택합니다. `ANDCLoopback`에 둘을 지정하고 Play Mode에 진입합니다. 직접 구현할 때는 애니메이션 평가 후에 캡처하고 적용합니다. Avatar가 유효하지 않거나 필요한 본이 없으면 `Bind()`가 false를 반환합니다.

| 레이아웃 | 적합한 경우 | 양쪽에서 맞출 설정 |
| --- | --- | --- |
| 전용 AND1 / AND2 | `ANDCCodec`을 사용하는 기존 구현 | 같은 모델, Compact Layout 끄기 |
| Compact/1 | 작은 고정 레이아웃이 필요하고 간혹 큰 오차를 허용할 때 | Compact Layout 켜기, 같은 보정 설정 |
| Compact/2 | 받아들인 모든 관절이 로컬 각도 오차 한도를 지켜야 할 때 | Bounded Error도 켜고 Max Error (degrees) 맞추기 |

Compact/1은 보정 슬롯을 최대 8개 사용합니다. 임계값은 슬롯이 남을 때 보정을 시작하는 기준이지 **오차 상한이 아닙니다**. Compact/2는 후보를 복원해 오차를 검사합니다. 잔차 보정, 일부 관절의 절대 회전 기록, 전체 배열 패킹 또는 원본 저장을 사용할 수 있습니다. 관절별 로컬 각도 제한은 손발의 접촉 위치까지 보장하지 않습니다.

## 스트림 직접 사용하기 {#use-the-stream-directly}

임포트한 `ANDCModel model`로 다음 항목을 한 번만 초기화합니다.

```csharp
var schema = ANDCSchema.BoundedPose(model.VectorModel, 0.25f);
var encoder = new ANDCStream(schema) { Search = PoseSearch.Adaptive };
var pose = new ANDCFrame(schema);
var buffer = new byte[schema.MaxPacketSize];
```

업데이트마다 `model.Joint(i)`의 로컬 회전을 `rotations[i]`에 넣습니다. 배열 길이는 정확히 `model.JointCount`여야 합니다. `Send`는 직접 구현한 전송 콜백입니다.

```csharp
if (pose.TrySet(0, hips.localPosition) &&
    pose.TrySet(1, hips.localRotation) &&
    pose.TrySetArray(2, rotations) &&
    encoder.TryEncode(pose, buffer, out int size))
{
    Send(buffer, size);
}
```

수신측에서 [TryDecode](streaming.md)를 호출한 뒤 필드 0과 1은 `Vector3`와 `Quaternion`으로, 필드 2는 `TryGetArray<Quaternion>`으로 읽습니다. 컴포넌트를 사용한다면 `sender.TryEncode(buffer, out int size)`와 `receiver.TryApply(buffer, size)`를 호출합니다. Compact는 인수 하나만 받는 오버로드를 거부합니다.

## 바이트 한도 설정하기 {#set-a-byte-limit}

처음에는 `sender.MaxPacketSize`만큼 할당하고 **Packet Limit (B)**을 0으로 둡니다. 관절 51개의 오차 제한 포즈는 최대 857 B가 필요할 수 있습니다. 앞부분 9 B, 원본 Hips 28 B, 관절 816 B, CRC 4 B의 합입니다. 모델 학습 시 정한 예산은 이 경우를 포함하지 않습니다.

크기 제한이 있다면 오차 제한 컴포넌트의 `byteBudget`을 정하거나 `TryEncode`에 예산을 전달하세요. `LastEncodedBytes`와 함께 `RejectedFrames`도 확인합니다. 인코딩에 실패하면 버퍼에 남은 이전 데이터를 보내지 마세요.

| `PoseSearch` | 오차 제한 회전의 탐색 방식 |
| --- | --- |
| `Adaptive` | 현재 계수, 모델과 남은 공간으로 한 가지 비트 배분을 고릅니다. |
| `FitBudget` | 예산에 맞는 후보가 나올 때까지 시도합니다. 선형 모델은 표준 후보를 추가 조정할 수 있습니다. |
| `Smallest` | 추가 조정 없이 네 후보의 길이를 비교합니다. 한 후보만 계산할 때보다 연산이 늘어납니다. |
| `Standard`, `Compact`, `Lean`, `Fine` | 각각 모델의 기본 폭 사용, 마지막 여덟 그룹 축소, 전체 그룹 축소, 전체 그룹 확대를 지정합니다. |

탐색 방식만 바꿀 때는 송신측만 바꾸면 됩니다. 모델이나 각도 한도를 바꾸면 양쪽의 레이아웃을 다시 만듭니다. 관절별 교체 기능을 쓰기 전에 수신측을 업데이트하고 [셰이더](shaders.md)를 다시 컴파일하세요. 0.2.0 이전 Compact/2 리더는 제어 바이트의 비트 7을 거부할 수 있습니다.

[셰이더에서 전용 포즈 읽기](shaders.md#dedicated-pose-format)
