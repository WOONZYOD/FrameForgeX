# FrameForge X

Локальное WPF-приложение для диагностики Windows, управления проверенными обратимыми настройками, мониторинга, безопасной очистки, анализа процессов и измерения кадров Fortnite.

## Сборка

Требуется Windows 10/11 x64 и .NET 10 SDK 10.0.100.

- Локально: запустите `BUILD_FRAMEFORGE_X_NOW.bat`.
- Через приватный GitHub Actions: следуйте `BUILD_ON_GITHUB_RU.md`.

Сборка выполняет restore, Release build, оба набора тестов и self-contained publish. До успешного Windows build/test/run программа не считается проверенной. В исходном архиве готового EXE нет.

## Документы

- `docs/USER_GUIDE_RU.md` — руководство пользователя.
- `docs/FEATURES.md` — возможности.
- `docs/VERIFIED_TWEAKS.md` и `docs/REJECTED_TWEAKS.md` — принятые и отклонённые настройки.
- `docs/KNOWN_LIMITATIONS.md` — ограничения.
- `docs/DEEP_AUDIT_2026-11-30.md` — результаты последнего статического аудита.
- `docs/TEST_REPORT.md` — статус тестов.

FrameForge не отключает Microsoft Defender, брандмауэр Windows, UAC, Windows Update или античит. Изменения системных настроек требуют подтверждения и предусматривают резервную копию/откат.
