# Впадлу

Плеер для Windows x64 на .NET 10, WPF и NAudio. Проигрывает MP3 и WAV, запоминает список файлов и громкость. Поддерживает повтор, перемотку и усиление до 300% с ограничителем пиков.

В «Моей волне» можно искать треки по всему SoundCloud и запускать рекомендации по истории прослушивания. Доступны лайки, плейлисты, Weekly Wave и Daily Drops. Открытая недельная или дневная подборка обновляется каждые 30 минут. Чтобы ставить лайки, войди через окно SoundCloud.

### Запуск

Для готового `Vpadlu.exe` нужен [.NET Desktop Runtime 10 x64](https://dotnet.microsoft.com/download/dotnet/10.0). Для SoundCloud также нужен [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).

Перетащи файлы в окно или нажми **Ctrl + O**. Правой кнопкой можно убрать трек из списка, сохранив файл на диске. **Ctrl + K** открывает поиск SoundCloud. **R** переключает повтор.

| Глобальные клавиши | Действие |
|---|---|
| Alt + Ё | Пауза или продолжение |
| Alt + 1 | Предыдущий трек |
| Alt + 2 | Следующий трек |
| Alt + 3 | Громче |
| Alt + 4 | Тише |

Используй цифры верхнего ряда. Если комбинацию уже заняла другая программа или предыдущая версия плеера, при запуске появится предупреждение.

### Сборка

В Windows с установленным .NET 10 SDK выполни в корне репозитория

```powershell
dotnet build Vpadlu.slnx -c Release
dotnet publish src/Vpadlu.csproj -c Release -o artifacts
```

Готовый файл появится в `artifacts/Vpadlu.exe`.

### Проверки

```powershell
dotnet run --project tests/PlayerTests.csproj -c Release
dotnet run --project tests/PlayerTests.csproj -c Release -- --catalog
dotnet run --project tests/PlayerTests.csproj -c Release -- --wave
dotnet run --project tests/PlayerTests.csproj -c Release -- --bench
```

Проверки используют отдельные профили и синтетические записи. Нужны устройство вывода звука и доступ к SoundCloud. Для проверки конкретных открытых подборок задай имена профилей в переменных `VPADLU_WEEKLY_PROFILE` и `VPADLU_DAILY_PROFILE`. Режим `--bench` измеряет частную резидентную память плеера и его процессов WebView2, а также среднюю нагрузку на процессор за 5,5 секунды в каждом режиме.

### Данные и ограничения

Для совместимости с предыдущими версиями настройки и локальный профиль хранятся в `%LOCALAPPDATA%\NaPovtore`. В этой папке есть пути к трекам, история рекомендаций и данные сеанса WebView2. Не публикуй её.

Это независимый проект. Воспроизведение использует виджет SoundCloud, списки загружаются с сайта. Доступность треков, подборок и усиления зависит от сервиса. Изменения на сайте могут повлиять на работу интеграции.
