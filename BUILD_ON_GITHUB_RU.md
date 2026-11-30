# Как безопасно собрать FrameForge X через приватный GitHub-репозиторий

GitHub здесь нужен не для публикации программы. GitHub Actions предоставляет временный Windows Server 2022 runner, на котором можно выполнить настоящий `dotnet restore`, Release build, оба набора тестов и публикацию WPF-приложения. Репозиторий нужно оставить **Private**. Он не будет общедоступным, но исходники будут храниться в вашей учётной записи GitHub.

## Вариант через GitHub Desktop (самый простой)

1. Установите GitHub Desktop с официального сайта: https://desktop.github.com/ и войдите в свой аккаунт GitHub.
2. В GitHub Desktop выберите **File → New repository**.
3. Укажите имя `FrameForgeX`. В `Local path` выберите папку, где можно создать новую папку проекта, например `C:\Projects`. Для `.gitignore` выберите `VisualStudio`; лицензию можно оставить `None`.
4. Нажмите **Create repository**. GitHub Desktop создаст локальный репозиторий `FrameForgeX`.
5. Распакуйте архив исходников FrameForge X в отдельную папку. Скопируйте **всё содержимое** корня проекта в созданную папку репозитория. Нужны все `src`, `tests`, `scripts`, `docs`, `global.json`, `Directory.Build.props`, `FrameForge.slnx`, `BUILD_FRAMEFORGE_X_NOW.bat` и скрытая папка `.github`.
6. Проверьте, что существует файл `.github\workflows\windows-build.yml`. В Проводнике включите **Вид → Показать → Скрытые элементы**, если папка `.github` не видна.
7. Вернитесь в GitHub Desktop. В списке изменений должны появиться файлы проекта. В поле Summary напишите `Add FrameForge X source and Windows CI`, нажмите **Commit to main**.
8. Нажмите **Publish repository**. Убедитесь, что включён флажок **Keep this code private** (или выберите `Private` в настройках публикации). Только после этого нажмите Publish.
9. После отправки коммита workflow должен запуститься автоматически. Откройте репозиторий на GitHub → **Actions** → `FrameForge X - Windows x64 build`. Если запуск не появился, выберите workflow и нажмите **Run workflow**.
10. Откройте завершённый запуск. Если он зелёный, внизу страницы в разделе **Artifacts** скачайте `FrameForgeX-Windows-x64-*`.

## Что будет внутри артефакта

- `FrameForgeX.exe` — self-contained приложение Windows x64;
- `SHA256SUMS.txt` — размер, SHA-256 и commit сборки;
- build log — вывод restore/build/test/publish.

Если workflow красный, EXE не считать готовым. Скачайте build log и пришлите его сюда — по конкретной ошибке можно будет продолжить исправления. Не присылайте пароль, токен GitHub или секретные ключи.

## Важно о приватности

- Репозиторий должен быть **Private**, а не Public.
- GitHub Actions запускается от имени GitHub на временном Windows runner. Код будет обработан инфраструктурой GitHub для сборки.
- Workflow не отключает Defender, Firewall, UAC, Windows Update или защиту runner и не выполняет игровые твики на runner.
- Подключение GitHub к ChatGPT — отдельный шаг. Если подключить GitHub, я смогу работать с доступными репозиториями и CI через интеграцию; без подключения я не вижу ваш аккаунт и не могу сам запустить workflow в нём.
