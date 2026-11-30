# Отчёт о тестировании

**Статус: тесты НЕ запускались.** В среде проверки отсутствуют .NET SDK, MSBuild, PowerShell и Windows runtime. Текущий отчёт описывает только написанные проверки, а не их успешное выполнение.

В `tests/FrameForge.Tests` проверяются статистика кадров, CSV PresentMon, предупреждение о разных профилях, безопасность идентификации процессов, детектор утечек, узкое место, безопасность путей очистки (включая reparse/symlink), StartupApproved, INI, сохранение ReadOnly у Fortnite config, движок настроек (подтверждение, применение, откат, сбой записи, восстановление Pending и повторный откат после неудачного автоматического отката), целостность каталога.

В `tests/FrameForge.Tests.Windows` проверяется реальный реестр в отдельной ветке `HKCU\Software\FrameForgeTests`, которая удаляется после тестов.

Запуск на Windows 10/11 x64 с .NET 10 SDK:

```powershell
dotnet test tests/FrameForge.Tests/FrameForge.Tests.csproj -c Release
dotnet test tests/FrameForge.Tests.Windows/FrameForge.Tests.Windows.csproj -c Release
```

После реального запуска впишите сюда фактическое количество passed/failed/skipped и приложите журналы. Не отмечайте тесты как пройденные заранее.
