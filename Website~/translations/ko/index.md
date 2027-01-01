# Adaptive Neural Data Compression

ANDC 0.2.0은 Unity에서 여러 타입의 값을 하나의 바이트 패킷으로 압축하는 라이브러리입니다. 각 패킷을 독립적으로 복원하므로 이전 패킷을 놓쳐도 다음 패킷을 읽을 수 있습니다. 전송 방식과 순서, 적용 시점은 애플리케이션이 결정합니다.

[첫 패킷 만들기](quickstart.md)에서는 실수 채널 64개와 일련번호를 C#으로 압축하고 복원합니다. 학습 데이터나 모델 없이 실행할 수 있습니다.

## 목적별 안내 {#choose-a-path}

| 하려는 작업 | 읽을 문서 |
| --- | --- |
| 식별자는 정확히 보존하고 측정값에만 작은 오차 허용하기 | [필드와 오차 한도](schema.md) |
| 버퍼를 재사용하고 누락 필드와 손상 패킷 처리하기 | [스트리밍 API](streaming.md) |
| 입력에 따라 패킷 크기가 달라지는 이유 이해하기 | [블록 선택과 양자화](compression.md) |
| 서로 연관된 채널의 예측 모델 학습하기 | [데이터 준비와 모델 학습](training.md) |
| 관절 각도 오차를 제한하면서 리그 복원하기 | [휴머노이드 포즈](poses.md) |
| 머티리얼에서 특정 필드 읽기 | [셰이더 디코딩](shaders.md) |
| 패킷 분석기 작성하기 | [바이너리 레이아웃](packets.md) |
| 모델을 쓰기 전후의 압축 효율 비교하기 | [측정과 진단](measurement.md) |

## 무엇을 전송하나요? {#what-goes-on-the-wire}

```text
Shared once      Ordered schema + optional model
                           |                 |
Each update    Values -> Encoder -> bytes -> Decoder -> Values
```

패킷에는 스키마 정의 대신 스키마를 식별하는 지문이 들어갑니다. 먼저 양쪽에 같은 스키마와 모델을 배포하세요. CPU 디코더는 값을 `ANDCFrame`에 복원합니다. 셰이더는 스키마로 만든 레이아웃 텍스처를 참조해 패킷 텍스처에서 필요한 값을 읽습니다.

표준 패킷에는 모델이 필수가 아닙니다. 모델이 있어도 인코더는 입력에 따라 예측 없이 블록을 저장할 수 있습니다. 허용할 오차는 필드에 지정한 **압축 정책**이 결정합니다.

[저장소](https://github.com/kibalab/ANDC) · [0.2.0 릴리즈](https://github.com/kibalab/ANDC/releases/tag/v0.2.0)
