# fixtures/simple — еталон примітивного двигуна (план 07)

* `simple_engine_ref.py` — еталонна реалізація `SimpleForecastEngine` на Python (лише стандартна бібліотека) і генератор векторів.
* `simple_cases.json` — 21 сценарій: `parameters`, `settings`, `request`, `history`, `expected`.

C#-тест `SimpleEngineGoldenTests` читає `simple_cases.json`, будує `ForecastRequest`/`HistorySnapshot`, запускає двигун і порівнює:
цілі (`p15/p50/p85Minutes`) — точно; `double` — з абсолютним допуском `1e-9`; списки аналогів — за порядком і ключами.

Формат запису:

* `request.excluded / forced` — списки **ключів** (`key`) задач історії; `request.hints` — `{ key: "less"|"normal"|"more" }`.
  Тест зіставляє ключ із довільним `Guid`, який сам призначає.
* `history[]` — `key`, `issueType`, `components[]`, `labels[]`, `complexity|null`, `tokens[]` (токени задано напряму — токенізатор у векторах не бере участі),
  `completedAt`, `activeMinutes`, `originalEstimateMinutes|null`.
* `expected.analogs[]` — `key`, `rank`, `distance`, `similarity`, `weight`, `excluded`, `addedManually`, `hint`, `whySimilar[{code,value?}]`, `contribution{type,labels,components,complexity,text}` (`null` для пропущених ознак);
  `expected.nearest[]` — для відмов; `expected.usableIssueCount`; `expected.risk{exceedProbability,level}|null`.

Перегенерація: `python3 simple_engine_ref.py`. Змінювати еталон можна лише разом із планом 07 і C#-двигуном (спершу план, потім еталон, потім код).
Швидка перевірка адекватності на синтетичному проєкті (інформативно): `python3 simple_engine_ref.py --smoke`
(очікувано близько: coverage[P15,P85] ≈ 0.62, MALE двигуна ≈ 0.57, MALE медіани проєкту ≈ 0.71).
