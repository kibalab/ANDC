# 데이터 준비와 모델 학습

채널들이 함께 변하고 모델 없는 [기준 측정](measurement.md)에서 패킷 크기를 더 줄여야 할 때 모델을 검토합니다. 거의 일정한 필드는 이미 작게 저장됩니다. 학습 데이터에 변화가 전혀 없으면 벡터 학습기가 입력을 거부합니다.

저장소 루트에서 명령을 실행하거나 압축을 푼 패키지에 맞춰 경로를 바꾸세요. 독립된 Python 환경에 NumPy와 PyTorch를 설치합니다. 기준 학습 환경은 CPU, Python 3.10, NumPy 1.26.4, PyTorch 2.11.0입니다. 런타임에는 Python이나 학습된 가중치가 포함되지 않습니다.

## 벡터 블록 학습 {#learn-a-vector-block}

1. 업데이트 하나를 한 행으로 기록합니다. 학습, 평가, 실제 입력에서 열 순서와 스케일, 단위를 맞춥니다. 예를 들어 정규화된 제어값 128개는 128열로 기록합니다.
2. 헤더 없는 CSV 또는 2차원 `.npy`로 저장합니다. 각 행에는 유한한 실수 성분이 4~1,024개 필요합니다. 한 동작의 인접 프레임을 번갈아 나누기보다 별도 녹화를 평가용으로 남깁니다.
3. 다음 명령을 실행한 뒤 평가 데이터의 추정 결과를 확인합니다.

```sh
python Packages/com.kibalab.andc/Tools~/train_vectors.py train.csv Levels.andc --test holdout.csv --bytes 32 --tolerance 0.002
```

`--bytes`는 전체 패킷이 아닌 잠재값의 예산입니다. 4~200의 4의 배수를 지정합니다. `--rank`는 4~128의 4의 배수입니다. 단위 쿼터니언 xyzw 묶음이나 동일한 구성을 가진 `.andcposes` 파일에는 `--rotations`를 추가합니다. 이때 허용 오차의 단위는 도입니다.

회전 학습에는 **행마다 회전이 최소 두 개** 필요합니다. 4열씩 묶은 8~1,024열 데이터나 매핑된 관절이 2개 이상인 `.andcposes` 파일을 사용하세요. 회전 하나의 특징은 3개로 잠재 벡터의 최소 너비 4보다 작습니다. 관절 하나만 보낼 때는 학습 없이 `Quaternion` 필드를 사용하세요.

`Levels.andc`를 `Assets`에 넣으면 임포터가 `ANDV` 헤더를 읽어 `ANDCVectorModel`을 만듭니다. 이 에셋을 다음 예제의 `levelsModel`에 할당하세요.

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

반복 조명 큐나 서로 연관된 표정 제어에는 `--method channels`를 시험하세요. 신경망이 아닌 선형 예측기입니다. 보정 바이트가 줄어드는 입력 채널을 고르고 각 출력을 선택한 채널 하나 또는 자주 등장하는 값으로 예측합니다. 연속 페이드는 기본 신경망이 더 유리할 수 있습니다. 같은 미학습 녹화에서 두 방식과 일반 패킹을 비교하세요.

```sh
python Packages/com.kibalab.andc/Tools~/train_vectors.py cues.csv CueChannels.andc --method channels --test unseen.csv --bytes 36 --tolerance 0.002
```

학습과 평가에는 각각 독립된 헤더 없는 CSV 또는 숫자 `.npy`를 쓰세요. 4~256열, 0~1 범위, 동일한 채널 순서가 필요합니다. 학습은 2행 이상이어야 하며 최대 4,096행을 표본으로 사용합니다. 평가 자료는 가중치에 반영하지 않습니다. CPU 전용이며 8비트 정밀도(1/510 ≤ 허용 오차 < 1/254)용입니다. 4B 단위의 8~132B 한도는 잠재값 한도이지 패킷 한도가 아닙니다. 예를 들어 36B 안에서 16채널을 골라 20B만 쓸 수 있습니다.

숫자 ANDV로 임포트하고 모델의 **Quantize Corrections**를 켜세요. Bounded Compact에서 같은 범위와 오차를 지정합니다. 출력하는 Compact/2 예상 크기는 13B 오버헤드와 전체 패킹 전환을 포함합니다. 반올림에 따라 선택이 달라질 수 있으므로 [Profile Analyzer](#profile-analyzer)로 확인하세요. 정규화된 성분이 N개라면 패킹용 13 + N바이트에 외부 프레이밍을 더해 예산을 잡으세요. 학습과 배포 권한이 있는 녹화만 사용하세요.

## Unity에서 프로필 비교 {#profile-analyzer}

**ANDC > Profile Analyzer**에서 학습에 쓰지 않은 녹화를 선택합니다. 리그와 샘플링 주파수를 지정한 Humanoid 클립, 관절 순서가 같은 `.andcposes`, 또는 헤더 없이 매 행의 열 수가 일정한 0~1 제어값 CSV를 사용하세요. 포즈 녹화에는 관절의 로컬 회전만 있습니다. 분석은 실제 루트 이동 대신 Hips 위치 (0,1,0)과 단위 회전을 사용합니다.

호환 모델을 최대 4개 지정하면 각각과 전체 그룹을 비교합니다. 첫 모델이 기본입니다. 제어값은 학습 없는 패킹도 비교합니다. 선택 간격과 숫자 Q8 설정은 송신기와 맞추세요. **Packet Limit**은 ANDC 크기만 제한하며 0이면 스키마 최대값입니다. 선택적 프레이밍 프리셋은 비교용 오버헤드를 더하고 포즈 재시도를 켤 수 있지만 다른 트래픽은 모사하지 않습니다.

**Analyze**로 수용한 패킷을 모두 복원해 성분별 절대 오차 또는 각도 한도를 검사합니다. 위반 없는 결과 중 거절 수, P99, 최대, 평균 패킷 크기 순으로 비교합니다. 전부 수용하고 평균 크기가 줄어야 추천합니다. 백분위수와 절감률은 수용한 표본 기준입니다. 에디터 CPU 시간은 입력 로드, 렌더링, 네트워크 지연을 제외합니다. **Export CSV**로 패킷·프레이밍·기준 바이트를 구분해 내보냅니다. 배포 전에 다른 녹화로도 반복하세요.

## 휴머노이드 포즈 학습 {#learn-a-humanoid-pose}

**ANDC > Export Training Poses**에서 Humanoid Animator와 대표 클립을 선택합니다. `train.andcposes`를 저장하고 같은 리그의 다른 클립으로 `holdout.andcposes`를 내보냅니다. `ANDP`의 한 행에는 Hips를 제외한 관절의 로컬 회전이 정해진 순서로 들어갑니다. Hips와 루트 이동은 학습하지 않습니다.

```sh
python Packages/com.kibalab.andc/Tools~/train.py train.andcposes Performer.andc --test holdout.andcposes --packet-bytes 128 --corrections 1 --linear
```

이 명령은 적응형 `AND2` 포즈 모델을 생성합니다. 128 B는 헤더와 보정 슬롯 하나를 포함한 전용 포즈 포맷의 예산입니다. Compact 패킷의 크기 제한이 아닙니다. `Performer.andc`를 임포트하면 `ANDCModel`과 그 하위 에셋 `VectorModel`이 생성됩니다. 다음은 [리그 연결](poses.md) 단계입니다.

- `--linear`는 디코더의 제곱 항 없이 회전 기저를 구합니다. 이 옵션을 빼면 같은 예산에서 비선형 모델과 비교할 수 있습니다.
- `--linear --calibrate`는 CPU에서 기저와 계수의 배율을 조정합니다. 새 파일에 저장하고 같은 평가 데이터로 비교하세요. 추가 학습이 패킷 크기 감소를 보장하지는 않습니다.
- 이전 `AND1` 포맷이 필요하면 적응형 옵션 대신 `--latent 64`를 사용합니다. AND1은 Compact를 지원하지 않습니다.

수신측에는 **같은 출력 파일**을 배포하세요. 같은 이름으로 다시 학습하더라도 가중치는 달라질 수 있습니다. 모델을 바꾸면 스트림과 셰이더 레이아웃을 다시 만듭니다. 배포 전에는 학습에 쓰지 않은 동작의 패킷 크기, 거부 횟수, 오차를 비교하세요.
