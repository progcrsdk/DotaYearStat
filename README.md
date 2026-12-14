# 🎮 Dota 2 Wrapped

**Интерактивная статистика игрока Dota 2 с визуализацией итогов года** — в стиле Spotify Wrapped, но для Dota.
Статистика доступна по ссылке - https://dotayearstat.onrender.com/index.html

[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![C#](https://img.shields.io/badge/C%23-12-239120?style=flat-square&logo=csharp)](https://learn.microsoft.com/en-us/dotnet/csharp/)
[![License](https://img.shields.io/badge/License-MIT-green?style=flat-square)](LICENSE)
[![OpenDota](https://img.shields.io/badge/API-OpenDota-orange?style=flat-square)](https://docs.opendota.com/)

---

## 📖 О проекте

**Dota 2 Wrapped** — веб-приложение, которое собирает статистику матчей игрока за выбранный год и превращает её в интерактивный отчёт. Достаточно указать SteamID64 — и ты получаешь полный разбор своей игры.

### Возможности

- **Ранг игрока** — настоящая медаль и звёзды дивизиона (STRATZ CDN)
- **Радар-диаграмма** профиля (Farm / Combat / Win / Survive / Push)
- **Кольцевой график** винрейта
- **Heatmap активности** за год в стиле GitHub
- **Топ героев** за год и за всё время с портретами
- **Топ союзников** — с кем чаще всего играл и какой винрейт в паре
- **Распределение по ролям** (Safe / Mid / Off / Soft / Hard Support)
- **Достижения** — «Душа команды», «Палач», «Марафонец», «Магнат» и другие
- **Проксирование картинок** — работает даже там, где недоступен Steam CDN; после первого успешного запроса приложение может работать офлайн

---

## 🛠️ Стек технологий

| Компонент | Технология |
|---|---|
| Backend | C# / ASP.NET Core 8 (Minimal APIs) |
| HTTP-клиент | `HttpClient` + `System.Text.Json` |
| Источник данных | [OpenDota API](https://docs.opendota.com/) |
| Frontend | Чистый HTML/CSS/JS (SPA) |
| Кэширование | In-memory + файловое |

---

## 🚀 Быстрый старт

### Требования

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Стабильное интернет-соединение (в некоторых регионах для доступа к OpenDota и STRATZ CDN может понадобиться VPN)

---

## 🆔 Как узнать свой SteamID64

Приложению нужен числовой **SteamID64** (17 цифр).

### Способ 1 — через сайт

1. Открой [steamid.xyz](https://steamid.xyz)
2. Вставь ссылку на свой профиль Steam или введи никнейм
3. Скопируй значение **SteamID64** (например, `76561198265501234`)

### Способ 2 — из URL профиля

Открой свой профиль в Steam и скопируй ссылку из адресной строки:

```
https://steamcommunity.com/profiles/76561198265501234
                                    ^^^^^^^^^^^^^^^^^
                                    это и есть SteamID64
```

> ⚠️ С недавнего времени ссылки вида `steamcommunity.com/id/никнейм/` **поддерживаются**.

---

## 📡 API Endpoints

### `GET /api/v1/wrapped/{steamId64}`

Основной endpoint. Возвращает полную статистику игрока.

**Параметры:**

| Параметр | Тип | Описание |
|---|---|---|
| `steamId64` | path | 17-значный SteamID64 |
| `year` | query (optional) | Год статистики (по умолчанию — текущий) |

**Пример запроса:**

```bash
curl "https://localhost:7217/api/v1/wrapped/76561198265501246?year=2026"
```

**Структура ответа:**

```json
{
  "steamId": "76561198265501123",
  "personaName": "nickname",
  "avatarUrl": "https://...",
  "totalMatches": 183,
  "wins": 93,
  "losses": 90,
  "winrate": 50.8,
  "avgKda": 3.98,
  "rankTier": 62,
  "rankName": "Ancient",
  "rankIndex": 6,
  "rankStars": 2,
  "isImmortal": false,
  "topHeroes": [ ... ],
  "allTimeTopHeroes": [ ... ],
  "topPeers": [ ... ],
  "achievements": [ ... ],
  "activity": [ ... ]
}
```
## Архитектура

```
Dota/
├── Program.cs                    # Точка входа, регистрация DI, endpoints
├── Models/
│   ├── PlayerStatsDto.cs         # Основной DTO ответа
│   ├── HeroStatsDto.cs           # Статистика по герою
│   ├── PeerStatsDto.cs           # Статистика по союзнику
│   ├── RoleShareDto.cs           # Доля роли
│   ├── AchievementDto.cs         # Достижение
│   ├── ActivityDayDto.cs         # День активности
│   └── HeroInfo.cs               # Кэш-модель героя
├── Services/
│   ├── OpenDotaService.cs        # Основная логика: сбор статистики
│   ├── HeroCacheService.cs       # Кэш путей к портретам героев
│   └── SteamIdConverter.cs       # Конвертер SteamID64 → account_id
└── wwwroot/
    ├── index.html                # Frontend (SPA)
    ├── heroes/                   # Кэш портретов (создаётся автоматически)
    └── ranks/                    # Кэш медалей и звёзд (создаётся автоматически)
```

## Известные ограничения

- **Rate-limit OpenDota API** (~200 запросов/мин). При частых запросах может возвращаться `429`.
- **Приватные профили Steam** не индексируются OpenDota — вернётся ошибка `404`.
- **Топ союзников** запрашивает данные о каждом игроке отдельным запросом, поэтому первый запуск может занять 15–20 секунд.
- **Heatmap** строится только по публичным матчам (OpenDota не видит приватные лобби).

---

## 📄 Лицензия

MIT — используй как хочешь, но с указанием авторства.

---

## 🙏 Благодарности

- [OpenDota](https://www.opendota.com/) — за открытый API и парсинг матчей
- [SteamID.xyz](https://steamid.xyz/) — за удобный поиск SteamID64

*Made with ❤️ and a lot of GPM.*
