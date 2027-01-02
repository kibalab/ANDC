# Adaptive Neural Data Compression

ANDC는 매 업데이트의 값을 패킷 하나로 압축하는 Unity 라이브러리입니다. 하나의 패킷에 무손실 ID, 오차 한도를 정한 센서값, 관절 회전을 함께 담을 수 있습니다. 전송과 재생 시점은 애플리케이션에서 처리합니다.

[첫 패킷 만들기](quickstart.md)에서는 ANDC 0.4.0으로 학습 모델 없이 일련번호와 채널값 64개를 **93바이트**에 담습니다. 한 채널의 값만 바꿨을 때 같은 구성의 패킷이 **285바이트**가 되는 예도 확인합니다.

## 목적별 안내 {#choose-a-path}

| 하려는 작업 | 읽을 문서 |
| --- | --- |
| 식별자는 정확히 보존하고 측정값에만 작은 오차 허용하기 | [필드와 오차 한도](schema.md) |
| 버퍼를 재사용하고 누락 필드와 손상 패킷 처리하기 | [스트리밍 API](streaming.md) |
| 입력에 따라 패킷 크기가 달라지는 이유 이해하기 | [블록 선택과 양자화](compression.md) |
| 패키지 구성과 `.andc` 파일을 연결할 위치 확인하기 | [모델 선택과 파일 형식](models.md#choose-model) |
| 서로 연관된 채널의 예측 모델 학습하기 | [데이터 준비와 모델 학습](training.md) |
| 관절 각도 오차를 제한하면서 리그 복원하기 | [휴머노이드 포즈](poses.md) |
| 머티리얼에서 특정 필드 읽기 | [셰이더 디코딩](shaders.md) |
| 패킷 분석기 작성하기 | [바이너리 레이아웃](packets.md) |
| 모델을 쓰기 전후의 압축 효율 비교하기 | [측정과 진단](measurement.md) |

## 무엇을 전송하나요? {#what-goes-on-the-wire}

송수신 양쪽에 필드 정의와 순서가 같은 스키마를 준비하고, 모델을 쓴다면 같은 파일을 배포합니다. 패킷에는 스키마나 가중치 대신 식별자가 들어갑니다. 한 패킷을 놓쳐도 다음 패킷을 복원할 수 있습니다. [적합한 용도](why.md)와 [형식 선택 기준](architecture.md)을 참고하세요.

[C# API](csharp.md) · [HLSL API](hlsl.md) · [벤치마크](benchmarks.md) · [문제 해결](troubleshooting.md)

[저장소](https://github.com/kibalab/ANDC) · [0.4.0 릴리즈](https://github.com/kibalab/ANDC/releases/tag/v0.4.0)
