# Сборка FrameForge X

## Требования

- Windows 10/11 x64.
- .NET 10 SDK (версия проекта закреплена в `global.json`, базовая версия 10.0.100).
- Доступ к NuGet для восстановления зависимостей при первой сборке.

## Сборка одним запуском

Извлеките архив в обычную папку, затем дважды запустите:

```text
BUILD_FRAMEFORGE_X_NOW.bat
```

Скрипт вызывает `scripts/build.ps1`. Он последовательно выполняет restore, Release build, оба набора тестов и self-contained publish для `win-x64`. При любой ошибке процесс останавливается с ненулевым кодом; старый файл из `dist` не будет выдан за результат новой сборки.

Готовый файл после успешного выполнения:

```text
dist\FrameForgeX.exe
```

Полный журнал каждого шага и кодов завершения сохраняется в `build-logs\build-*.log`. После успешной публикации скрипт дополнительно проверяет наличие EXE, сигнатуру Windows PE (`MZ`) и выводит SHA-256.

## Ручная сборка

```powershell
dotnet --version
dotnet restore FrameForge.slnx
dotnet build FrameForge.slnx -c Release --no-restore
dotnet test tests/FrameForge.Tests/FrameForge.Tests.csproj -c Release --no-build
dotnet test tests/FrameForge.Tests.Windows/FrameForge.Tests.Windows.csproj -c Release --no-build
dotnet publish src/FrameForge.App/FrameForge.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

## Важно

Успех публикации сам по себе не заменяет проверку запуска интерфейса на Windows 11. После сборки нужно запустить EXE обычным пользователем, проверить страницы и операции восстановления, затем отдельно проверить только безопасные сценарии. Не запускать destructive tweaks для тестирования.

Проект не считается собранным, пока не сохранены успешные результаты build и обоих test-проектов. Статическая проверка исходников не заменяет компиляцию и запуск.
