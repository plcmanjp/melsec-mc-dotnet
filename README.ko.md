# MELSEC MC 통신 라이브러리

.NET 10에서 MC 3E와 4E를 읽는 라이브러리입니다. Q 호환 형식은 Binary와 ASCII, iQ-R 확장 형식은 Binary를 지원합니다. PLC 쓰기 명령은 제공하지 않습니다.

[GitHub Releases](https://github.com/plcmanjp/melsec-mc-dotnet/releases/latest)에서 `.nupkg` 파일과 SHA-256을 받습니다. 패키지를 `packages` 폴더에 넣고 .NET 10 프로젝트에서 다음 명령으로 설치합니다.

```sh
dotnet add package Melsec.Mc --source ./packages
```

## JSON으로 읽기

최신 Release의 CLI ZIP을 풀고 .NET 10 런타임이 설치된 환경에서 실행하세요.

```powershell
dotnet melsec-cli.dll read --device D100 --count 1 --json
dotnet melsec-cli.dll read --device D100 --count 1 --json --4e --ascii
```

```json
{"ok":true,"device":"D100","index":100,"radix":10,"values":[1234],"endCode":"0000"}
```

예시는 시뮬레이터의 D100을 1234로 설정한 결과입니다. JSON 읽기는 기본 127.0.0.1 TCP 5007을 사용합니다. `--ip`, `--port`, `--udp`로 변경합니다. 비트 한 점은 `--device M100 --bit`로 읽습니다. ZR은 10진수로 입력하며 index는 실제 주소 번호를 십진수로 표시합니다. JSON 모드에서는 쓰기를 받지 않습니다. 종료 코드는 성공 0, 통신 실패 1, 인수 오류 2입니다.

```json
{"ok":false,"error":"end_code","endCode":"0051"}
```

오류 유형은 `arguments`, `connection`, `timeout`, `protocol`, `end_code`입니다. PLC 응답 코드가 없으면 endCode는 null입니다.

## 시뮬레이터에서 읽기

[시뮬레이터](https://github.com/plcmanjp/melsec-mc-simulator/releases/latest)에서 아래 예제를 실행하면 로그에 `READ D100 x2`와 `READ M100 x1`이 표시됩니다.

![Reader 예제의 두 읽기 요청](https://raw.githubusercontent.com/plcmanjp/melsec-mc-dotnet/main/docs/client.png)

1. 로컬 시뮬레이터를 Q 형식, TCP, 5007번 포트로 시작합니다.
2. 호환 데모 자동값을 켜거나 D100과 M100의 가상 값을 바꿉니다.
3. 저장소에서 `dotnet run --project samples/Reader -- 5007 --monitor`를 실행합니다. Ctrl+C로 종료합니다.
4. UDP를 시험하려면 시뮬레이터의 UDP를 켜고 예제에 `--udp`를 추가합니다.

기본 형식은 3E Binary입니다. CLI의 `--4e`와 `--ascii`는 각각 또는 함께 지정합니다. C#에서는 `McClientOptions`의 `FrameType = McFrameType.FourE`와 `DataMode = McDataMode.Ascii`로 선택합니다. iQ-R 확장 옵션 `--iqr`은 ASCII와 함께 사용하지 않습니다.

D, ZR, M, L은 십진수, W, X, Y, B는 16진수로 입력합니다. ASCII의 D 주소는 999999까지입니다. 비트 주소는 16비트 범위에서 한 점씩 읽습니다. 한 번에 읽는 워드는 TCP 최대 960개, UDP Binary 최대 720개, UDP ASCII 최대 360개입니다. 실제 장치의 허용 범위는 별도로 확인해야 합니다.

Kotlin의 ZR10과 .NET의 ZR16은 같은 위치입니다. 주소 문자열 대신 JSON의 `index` 값 16으로 비교합니다. [공통 시험 실행법](CONTRIBUTING.md#cross-client-checks)을 참고하세요.

기본값은 낮은 워드 우선입니다. 높은 워드부터 읽으려면 `highFirst: true`로 지정합니다. 응답 오류나 취소 후에는 다시 연결합니다. UDP의 첫 외부 연결에는 5초 대기 시간이 있습니다. UDP 연결 성공만으로 상대의 응답을 확인할 수 없습니다.

진단 시간은 PC에서 관측한 값입니다. 통신 공백이 생기면 `Interrupt()`를 호출합니다. 짧은 펄스가 누락될 수 있습니다. 검증 범위는 모의 통신입니다.

[API 예제와 지원 범위](README.md)
