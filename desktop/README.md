# Сборка Canterlot Studio Portable

Для Windows x64 нужны Git, PowerShell 7.4+, Node.js 22 с npm, .NET SDK из global.json и системный компилятор .NET Framework 4.x. Команды выполняются из корня репозитория в чистом checkout.

```powershell
pwsh -File ./build.ps1 -Fetch
npm.cmd ci --prefix desktop
pwsh -File ./desktop/Portable.ps1
```

Первый шаг собирает закреплённое ядро из ConexyAI и прежний пакет WPF. В переносимый EXE из этого пакета попадает только каталог core-host. Если ядро уже собрано, пропустите первый шаг и передайте путь к каталогу через параметр -Core. Для повторной сборки ядра укажите новый каталог через -Output в build.ps1.

Результат — artifacts/Canterlot-Studio.exe. Для проверки протокола с локальным тестовым провайдером выполните команду ниже.

```powershell
dotnet run --project ci/acceptance/CoreSmoke -- wire (Resolve-Path ./artifacts/private/package/core-host/Harmony.ConexyHost.exe).Path
```

Фронтенд использует ChatLayout, BottomSheet, стили, иконки и модуль движения из [ConexyAI](https://github.com/rem1xzov/ConexyAI/tree/ad30a756dcbf4645275d90815432a26a42fbe92b/frontend/src). WebView2 загружает локальные ресурсы. Program.cs связывает события React с StudioStore и StudioHost. Переносимый клиент использует один агентный цикл. Командный режим, установщик и автоматическое обновление относятся к старому клиенту WPF.

Для проверки интерфейса запустите собранный EXE, откройте настройки, выберите локальный сервер, загрузите список моделей и откройте тестовую папку. Закройте приложение и запустите тот же EXE повторно.

Для проверки текущего интерфейса (а не устаревшего WPF) используется workflow `portable.yml`: он собирает тот же переносимый EXE, прогоняет проверки профилей и открывает оба меню в WebView2 на одноразовом Windows-раннере. Обычная сборка не публикует бинарник. Публикация точного прошедшего проверки EXE разрешена только при явно запущенном опубликовании на main или из ветки release/v0.4.1, совпадающей с проверенным main. Первый запуск скачивает и проверяет официальные компоненты Microsoft только после согласия.
