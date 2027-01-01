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

1. 수치는 학습 순서대로 넣습니다. 회전은 관절별 기준에 대한 상대 쿼터니언 `(v,w)` 중 `w >= 0`인 표현을 택해 `4v / (1+w)`로 바꿉니다. 관절마다 특징 3개가 됩니다. 기준에서 180° 가까이 회전하면 표현이 불연속적으로 바뀔 수 있습니다.
2. 아핀 변환으로 잠재 값 K개를 얻습니다. AND2·ANDV는 4개마다 비트 수(2~12)를, 최대 16개마다 스케일을 공유합니다. 비트 수는 모델에 있고 지수는 매번 전송합니다. AND1은 tanh 출력을 바이트로 양자화합니다.
3. 디코더는 `z`와 원소별 제곱을 조합합니다. 선형 모델의 제곱 항은 모두 0이라 계산을 건너뜁니다. 인코더는 **양자화 후** 복원값을 평가합니다. 보정 추가·대체 전송·거부 여부는 [패킷 정책](architecture.md#formats)이 결정합니다. 학습 손실만으로 오차 상한을 보장할 수는 없습니다.

## 바이너리 배치 {#files}

리틀 엔디언이며 매직은 ASCII 4바이트입니다. J는 Hips를 제외한 매핑 관절 수, N은 특징 수, K는 잠재 차원입니다. 쿼터니언은 xyzw 순서의 Float32 네 개입니다.

### ANDP {#andp}

```mermaid
flowchart TD
    Magic["ANDP"] --> Count["J : u32"]
    Count --> Bones["boneId : u8[J]"]
    Bones --> Frames["localRotation : quat[J]"]
    Frames -->|다음 프레임| Frames
```

### ANDV {#andv}

```mermaid
flowchart TD
    Magic["ANDV"] --> Shape["N, K, rotations : u32"]
    Shape --> Bits["width : u8[K/4]"]
    Bits -->|rotations = 1| Reference["reference : quat[N/3]"]
    Bits -->|rotations = 0| Matrices["행렬"]
    Reference --> Matrices
```

### AND1 / AND2 {#and1-and2}

```mermaid
flowchart TD
    Magic["AND1 / AND2"] --> Shape["J : u32, K : u32"]
    Shape --> Bones["boneId : u8[J]"]
    Bones -->|AND2| Count["maxCorrections:u8 width:u8[K/4]"]
    Count --> Reference["reference : quat[J]"]
    Bones -->|AND1| Reference
    Reference --> Matrices["행렬"]
```

`ANDP`는 모델이 아니라 학습 데이터입니다. `ANDV`는 `rotations = 1`일 때만 기준 회전을 포함합니다. 포즈 모델은 `N = 3J`입니다. 행렬은 행 우선 Float32이며 각 행의 첫 값은 편향입니다. 인코더 `K × (N+1)` 다음에 디코더 `N × (2K+1)`가 옵니다. 행렬은 [프레임](packets.md)에 넣지 않습니다.

## Unity API {#unity}

- `ANDCVectorModel`: `Features`, `Rotations`, `InputBytes`, `LatentSize`, `LatentBytes`, `IsLinear`, `Fingerprint`. `LatentSize`는 값 개수이고 `LatentBytes`에는 보정과 패킷 부가 정보가 포함되지 않습니다.
- `ANDCModel`: `JointCount` 미만의 인덱스로 `Joint(i)`, `Reference(i)`를 조회합니다. `PacketSize`는 전용 버퍼 크기이고 `BasePacketSize`는 보정 슬롯을 제외합니다. Compact에서는 AND2의 `VectorModel`과 스키마의 크기를 사용합니다.
- `ANDCHumanoid`: 리그 교체 후 `Bind()`를 호출합니다. `MaxPacketSize`를 할당하고 `TryEncode(buffer, out length)`에서 받은 길이를 `TryApply(buffer, length)`에 넘깁니다. `LastEncodedBytes`와 `RejectedFrames`를 확인합니다. [리그 예제](poses.md)
