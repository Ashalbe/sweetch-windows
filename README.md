# Sweetch для Windows

Файловый конвертер с круговым меню и локальной диктовкой Whisper. Эта сборка основана на [Sweetch от @mmmorozov](https://github.com/krllmrzv/Sweetch).

[Скачать установщик для Windows x64](https://github.com/Ashalbe/sweetch-windows/releases/latest/download/Sweetch-Setup-x64.zip) · [Все файлы релиза](https://github.com/Ashalbe/sweetch-windows/releases/latest)

<p align="center">
  <img src="docs/dark.png" width="48%" alt="Sweetch: красно-чёрная тема" />
  <img src="docs/light.png" width="48%" alt="Sweetch: бело-голубая тема" />
</p>

Перетащите файл и нажмите **Shift** для конвертации, **Ctrl** для инструментов или **Alt** для действий. Отпустите файл над нужным сектором. Для работы без мыши выберите файлы в Проводнике и нажмите **Ctrl + Alt + Space**.

## Запуск

Распакуйте установщик и запустите `Install-Sweetch.cmd`. Он скачает компоненты, соберёт Sweetch и откроет его. Для установки нужен интернет. Программа находится в области уведомлений рядом с часами. Двойной щелчок открывает настройки. Требуется Windows 10 (1809+) или Windows 11, x64.

Язык: **Как в системе / Русский / English**. Для остальных языков системы используется английский. Оформление: **Как в системе / Тёмная / Светлая**. Тёмная тема — красно-чёрная, светлая — бело-голубая.

Настройки хранятся в `%APPDATA%\Sweetch`, загружаемые инструменты — в `%LOCALAPPDATA%\Sweetch\tools`. Скриншоты и виртуальные вложения сохраняются в `Downloads\Sweetch`. Исходные файлы не перезаписываются.

## Диктовка и расшифровка

1. Запустите `speech\Install-Speech.cmd` из папки программы. Установщик размещает её в `%LOCALAPPDATA%\Programs\Sweetch-Windows-1.2.1`. Для установки речи нужен интернет и около 5 ГБ свободного места. Она скачивает Python, зависимости и модель Whisper large-v3.
2. Откройте Sweetch, поставьте курсор в поле ввода и нажмите **Ctrl+Shift+Пробел**. Повторное нажатие завершает диктовку и вставляет текст.
3. Для готовых аудио и видео выберите `TXT`, `SRT` или `VTT` в круговом меню.

Диктовка по умолчанию работает на CPU. Для первой установки с совместимым GPU NVIDIA и актуальным драйвером запустите `speech\Install-Speech.cmd -Cuda` из терминала. Этот вариант дополнительно скачивает библиотеки CUDA. После установки распознавание выполняется на компьютере, в том числе без интернета. Язык и сочетание клавиш можно изменить в разделе «Речь и диктовка».

## Форматы

Изображения, аудио, видео, PDF, документы, таблицы, презентации, субтитры и архивы. Доступные операции зависят от типа входного файла. **Pandoc 3.12.1 входит в сборку** для конвертации DOCX, Markdown, HTML, EPUB, RTF и TXT. FFmpeg скачивается через настройки. LibreOffice для части операций Office/PDF устанавливается отдельно. Обработка файлов локальная.

## Поддержать проект

- [DonatePay](https://donatepay.ru/don/1539048)
- USDT · TRC20: `TQHTy7kbk3ngYTUfrTpEeSi3hP38tnqJNU`
- [Telegram-канал](https://t.me/mmmorozov)

Новые сборки доступны на странице [релизов этого репозитория](https://github.com/Ashalbe/sweetch-windows/releases). Обратная связь в программе открывает Telegram исходного проекта.

## Сборка

Нужен .NET SDK 10. Сборка включает официальный Windows-пакет Pandoc с проверкой SHA-256; для этого нужен доступ к GitHub Releases. У конечного пользователя запросов к GitHub API для Pandoc нет. В PowerShell из папки проекта:

```powershell
./build.ps1
dotnet test tests/Sweetch.Tests -c Release
./publish/Sweetch.exe --self-test ./self-test
New-Item -ItemType Directory -Force artifacts | Out-Null
Compress-Archive -Path ./publish/* -DestinationPath ./artifacts/Sweetch-Windows-x64.zip
```

На машине с установленным Whisper и тестовой записью `russian-test.wav` в каталоге сервиса командой `./publish/Sweetch.exe --self-test-speech ./self-test` можно отдельно проверить диктовку и комплект библиотек .NET из опубликованной сборки.

## Лицензия

См. `LICENSE` и `THIRD-PARTY-NOTICES.md`. В них сохранены обязательные уведомления об авторских правах на используемый код и зависимости. Название Sweetch, изменения оформления и локализации — проект @mmmorozov.
