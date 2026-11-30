# FrameForge X — аудит и передача сборки

## Что проверено в этой сессии
- Исходный архив Клода: SHA256 `80237a66f8a5db97cf8df69b4b9411be5d118bfeda261f985966b68cfcc6eefe`; ZIP integrity test прошёл.
- Создана отдельная рабочая копия из защищённого исходного архива. Сам архив не изменялся.
- Проверены структура solution, все 14 `.csproj`, ссылки между проектами, WPF entry point, DI-регистрация страниц, Fortnite INI-профили, процессная политика закрытия, очистка файлов, Windows registry/power APIs и скрипт сборки.
- XML-файлы проекта и XAML нужно дополнительно проверить Windows SDK-ом; компилятор C# в этой среде отсутствует.

## Важное ограничение
В среде, где подготовлен этот пакет, нет `dotnet`, .NET SDK, MSBuild, PowerShell и Windows WPF runtime. Поэтому настоящий Windows `.exe` собрать и запустить здесь невозможно. Никакая сборка или тесты не объявляются успешными. Для получения EXE нужен Windows 10/11 x64 с .NET 10 SDK.

## Добавленное изменение
Добавлен отдельный Fortnite-профиль `Potato — Maximum FPS`:
- `sg.ViewDistanceQuality=0` — дальность прорисовки на минимуме;
- `sg.ResolutionQuality=100.000000` — не снижает внутреннее 3D-разрешение и не добавляет намеренное размытие;
- тени, эффекты, постобработка, текстуры, сглаживание, растительность и шейдинг на 0;
- VSync выключен.

Профиль подключён к списку Fortnite Lab через дополнительный класс; существующий `FortniteSettingsService`, резервное копирование, подтверждение и откат не переписывались. Добавлен unit test, но он НЕ запускался.

## Известные ограничения и находки аудита
1. Исходный проект изначально не компилировался и не тестировался — это прямо записано в `STATUS.md` и `docs/TEST_REPORT.md`.
2. Проект — WPF `net10.0-windows`, `win-x64`; сборка на Windows обязательна для реальной проверки UI и Windows API.
3. Fortnite интеграция меняет только уже существующие ключи `GameUserSettings.ini`; Performance Mode, DX11/12, NVIDIA Reflex и экранный режим в этой версии отмечены как ручные настройки игры.
4. Очистка NVIDIA/D3D shader cache не даёт прироста FPS и может вызвать повторную компиляцию шейдеров/статтеры — это корректно указано в описании категорий.
5. Background Killer защищает системные, драйверные и security-процессы; нельзя ослаблять эту политику ради «освобождения RAM».
6. Метрики CPU/GPU и сеть имеют документированные ограничения; ping до публичных узлов не равен ping до Fortnite.
7. Статический просмотр не заменяет compile/test/run. До сборки нельзя называть программу готовой.

## Команды на Windows
Из корня распакованного проекта:

```powershell
 dotnet --info
 dotnet restore FrameForge.slnx
 dotnet build FrameForge.slnx -c Release --no-restore
 dotnet test tests/FrameForge.Tests/FrameForge.Tests.csproj -c Release
 dotnet test tests/FrameForge.Tests.Windows/FrameForge.Tests.Windows.csproj -c Release
 dotnet publish src/FrameForge.App/FrameForge.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
 Get-FileHash .\dist\FrameForgeX.exe -Algorithm SHA256
```

Проверить запуск `dist\FrameForgeX.exe`, отсутствие ошибок старта, все 17 разделов, DPI/размер окна, права обычного пользователя и UAC-поведение. Не запускать destructive tweaks для проверки. Для реестра запускать только изолированные Windows tests.

## Что нужно сделать следующему исполнителю
1. Сначала собрать исходный solution без изменения логики; сохранить полный вывод build/test.
2. Исправить только доказанные ошибки компиляции/рантайма, с минимальным diff и тестами.
3. Запустить UI на Windows 11 и проверить все страницы/команды, особенно Backup/Restore, Cleanup dry-run, Background Killer protections, Gaming Mode restore.
4. Только после этого собрать self-contained single-file EXE и проверить его на чистом Windows профиле.
5. Провести отдельный замер Fortnite до/после: одинаковая карта/сцена, разрешение, режим рендера, FPS limit, длительность; сохранить AVG, 1% low, 0.1% low, frame time, CPU/GPU usage/temp/clock. Никаких обещаний 600/1000 FPS без фактического измерения.
6. Не отключать Defender, Firewall, UAC, Windows Update, античит и драйверные службы. Не использовать сомнительные TCP/HPET/таймерные твики, RAM cleaners и удаление shader cache как FPS-оптимизацию.
