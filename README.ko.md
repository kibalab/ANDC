<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/assets/ANDC-Badge-dark.svg">
  <img alt="ANDC" src=".github/assets/ANDC-Badge-light.svg" width="100%">
</picture>

[English](README.md) · [한국어](README.ko.md) · [日本語](README.ja.md)

**Adaptive Neural Data Compression**은 Unity에서 실시간 데이터를 압축하는 라이브러리입니다. ID는 정확히 보존하면서 제어값이나 회전의 오차를 제한할 수 있습니다. 각 패킷은 독립적이라 하나를 잃어도 다음 패킷은 복원할 수 있습니다.

[개발자 문서](https://kibalab.github.io/ANDC/ko/) · [동작 원리](https://kibalab.github.io/ANDC/ko/architecture/) · [릴리즈](https://github.com/kibalab/ANDC/releases) · [이슈](https://github.com/kibalab/ANDC/issues)

## 설치

Unity 2022.3에서 **Window > Package Manager**를 열고 **+ > Add package from git URL**에 다음 주소를 입력합니다.

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.4.0
```

또는 [패키지 ZIP](https://github.com/kibalab/ANDC/releases/download/v0.4.0/com.kibalab.andc-0.4.0.zip)을 `Assets` 바깥의 유지할 폴더에 풀고 **Add package from disk**에서 `package.json`을 선택합니다. 한 프로젝트에서는 두 방법 중 하나만 사용하세요.

런타임에는 Unity 애니메이션 모듈과 리틀 엔디언 환경이 필요합니다. 자체 어셈블리 정의를 쓰는 경우 `K13A.ANDC` 참조를 추가합니다. 네임스페이스도 같은 이름입니다. Python은 모델을 학습할 때만 필요합니다.

처음에는 **Samples > Data Loopback**을 사용해 보세요. 모델이나 학습 데이터 없이 실행할 수 있습니다.

[사전 학습 모델](https://kibalab.github.io/ANDC/ko/models/#choose-model)은 설치한 패키지의 **Models** 폴더에 있습니다. 휴머노이드 리그 두 개에는 **Extended128**을, 제어값 8개가 16번 반복되는 배열에는 **RepeatedLights**를 지정해 보세요. 설치만으로 기존 스트림이 바뀌지는 않습니다.

## 압축과 복원

`K13A.ANDC`와 `UnityEngine`을 가져오고 `Start()` 안에서 실행합니다. 시퀀스는 무손실, 제어값 64개는 각각 최대 오차 0.002로 설정합니다.

```csharp
var schema = new ANDCSchema(DecoderTarget.Portable,
    new ANDCField("sequence", FieldType.Int32),
    new ANDCField("levels", FieldType.Float32Array, 64)
    {
        policy = CompressionPolicy.ErrorBounded,
        tolerance = 0.002f
    });

var stream = new ANDCStream(schema);
var input = new ANDCFrame(schema);
var output = new ANDCFrame(schema);
var packet = new byte[schema.MaxPacketSize];
var levels = new float[64];
for (int i = 0; i < levels.Length; i++)
    levels[i] = i / 63f;

if (input.TrySet(0, 42) && input.TrySetArray(1, levels) &&
    stream.TryEncode(input, packet, out int size) &&
    stream.TryDecode(packet, size, output) &&
    output.TryGet(0, out int sequence) &&
    output.TryGetArray<float>(1, out var values))
{
    Debug.Log($"{sequence}: {values.Length} levels in {size} bytes");
}
```

이 입력은 260 B에서 헤더와 CRC를 포함한 93 B로 줄어듭니다. 모두 0이면 33 B, 첫 값이 1.5이면 285 B입니다. 연속 실행 시 버퍼를 재사용하고 인코딩에 성공한 경우에만 앞의 `size`바이트를 보냅니다. 양쪽에 같은 스키마와 사용한 모델을 준비합니다. 전송·순서·재생 시점은 애플리케이션이 관리합니다.

## 측정 결과

Unity 2022.3 Windows Mono Player에서 상관관계가 있는 조명 128채널을 1,200회 측정한 결과 **512 B에서 평균 41.64 B**(37~153 B)로 줄었습니다. 최대 절대 오차는 0.001986으로 한도 0.002 이내였습니다. 반면 불리언 하나만 보내면 1 B에서 21 B로 늘었습니다. 패킷 부가 정보는 포함하고 공유 가중치와 전송 비용은 제외했습니다. [벤치마크](https://kibalab.github.io/ANDC/ko/benchmarks/)

| 하려는 작업 | 읽을 문서 |
| --- | --- |
| 식별자는 정확히 보존하고 측정값에만 작은 오차 허용하기 | [필드와 오차 한도](https://kibalab.github.io/ANDC/ko/schema/) |
| 버퍼를 재사용하고 누락 필드와 손상 패킷 처리하기 | [스트리밍 API](https://kibalab.github.io/ANDC/ko/streaming/) |
| 입력에 따라 패킷 크기가 달라지는 이유 이해하기 | [블록 선택과 양자화](https://kibalab.github.io/ANDC/ko/compression/) |
| 서로 연관된 채널의 예측 모델 학습하기 | [데이터 준비와 모델 학습](https://kibalab.github.io/ANDC/ko/training/) |
| 관절 각도 오차를 제한하면서 리그 복원하기 | [휴머노이드 포즈](https://kibalab.github.io/ANDC/ko/poses/) |
| 머티리얼에서 특정 필드 읽기 | [셰이더 디코딩](https://kibalab.github.io/ANDC/ko/shaders/) |
| 패킷 분석기 작성하기 | [바이너리 레이아웃](https://kibalab.github.io/ANDC/ko/packets/) |
| 모델을 쓰기 전후의 압축 효율 비교하기 | [측정과 진단](https://kibalab.github.io/ANDC/ko/measurement/) |

[C# API](https://kibalab.github.io/ANDC/ko/csharp/) · [HLSL API](https://kibalab.github.io/ANDC/ko/hlsl/) · [모델 구조](https://kibalab.github.io/ANDC/ko/models/) · [문제 해결](https://kibalab.github.io/ANDC/ko/troubleshooting/)

## 개발 및 기여

[Unity 패키지](Packages/com.kibalab.andc)와 연결된 [검증 프로젝트](Validation~)를 Unity 2022.3.22f1로 여세요. 검증용 녹화 데이터는 포함되지 않습니다. 버그 보고에는 환경, 필드 정의, 예산과 최소 재현 입력을 첨부해 주세요. 압축 변경 시 같은 입력으로 크기·오차·거부 횟수를 비교하고 왕복 테스트를 포함해 주세요. [Tora](Website~/README.md)

[MIT](LICENSE.md) © 2026 KIBA_Labs.
