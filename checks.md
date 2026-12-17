# checks.md — отчёт испытаний и описание SQL-команд

Практика ПП ПМ.05, вариант 17 («Автоматизация системы диспетчерского управления пассажирским транспортом»).
Изделие V17-01, база `pp05_v17`, исходное количество 2 шт., порт MySQL 33405.

Все запросы из раздела 1 записываются в `checks.sql` (кодировка UTF-8) и выполняются из папки `work` командой:

```powershell
dotnet run -- --query checks.sql
```

Запрос в файле заменяется следующим; в `checks.sql` всегда лежит один запрос.

## Исходные данные для расчётов

- Материалы на 1 изделие: евровинт 0,029 тыс. шт × 612 руб./тыс. шт; деталь 500х800 — 2 шт × 129; деталь 600х800 — 4 шт × 191; опора — 4 шт × 313; столешница — 1 шт × 3335.
- Операции на 1 изделие (ставка — руб./час, норма — часы): сборка 0,95 × 1570; распил 1,5 × 620; упаковка 0,5 × 1120.
- Ручной расчёт: материалы 17,748 + 258 + 764 + 1252 + 3335 = **5626,748**; операции 1491,5 + 930 + 560 = **2981,5**; одно изделие **8608,248** руб.
- Ожидаемые итоги: Q = 2 → 17216,496 → **17216,50**; Q = 3 → 25824,744 → **25824,74**; Q = 5 → 43041,24 → **43041,24**.
- Учебное условие: ставки операций трактуются как руб./час; округление до копеек выполняется один раз над итогом.

---

## 1. SQL-команды, использованные в работе

### 1.1. Запросы из checks.sql

**1) Список таблиц и представлений базы**

```sql
SELECT table_name FROM information_schema.tables
WHERE table_schema=DATABASE() ORDER BY table_name;
```

Назначение: убедиться, что `schema.sql` и `objects.sql` выполнены. `DATABASE()` возвращает имя текущей базы (`pp05_v17`). Результат: 11 таблиц (`customers`, `material_norms`, `materials`, `operation_norms`, `operations`, `order_audit`, `order_lines`, `orders`, `production_orders`, `products`, `users`) и 2 представления (`v_order_cost`, `v_product_cost`). Рис. 5.

**2) Заказчики до и после повторного импорта**

```sql
SELECT id,name,address,inn FROM customers ORDER BY id;
```

Назначение: проверить импорт `customers.json`: 6 строк, строковые коды с ведущими нулями, пустой ИНН у первой записи, поле `addres` из JSON перенесено в столбец `address`. Выполняется дважды: после `--init` и после `dotnet run -- --import` (повтор не должен создавать дубликатов; защита — первичный ключ `id` и `INSERT IGNORE`). Рис. 6, 7.

**3) Стоимость одного изделия (раздельная агрегация норм)**

```sql
SELECT * FROM v_product_cost ORDER BY id;
```

Назначение: получить материалы и операции на одно изделие. Для V17-01: `material_cost` = 5626.748, `operation_cost` = 2981.5; для «Комплект V17»: 320 и 155. Рис. 11.

**4) Итог заказа**

```sql
SELECT * FROM v_order_cost WHERE id=12;
SELECT * FROM v_order_cost WHERE id=13;
SELECT * FROM v_order_cost WHERE id=23;
```

Назначение: сверить SQL-итог с функцией приложения (`Calculations.OrderTotal`) и ручным расчётом. Номер заказа — фактический, полученный после сохранения. Результаты: 17216.50, 25824.74, 43041.24. Рис. 11, 13, 15.

**5) Заказ на производство и журнал для заказа № 12**

```sql
SELECT * FROM production_orders WHERE order_id=12;
SELECT * FROM order_audit WHERE order_id=12 ORDER BY id;
```

Назначение: проверить работу процедуры `sp_change_status` и триггеров `tr_order_created`, `tr_order_status`. Результат: в `production_orders` запись id = 1, order_id = 12, дата запуска 2026-12-09, подразделение «Основное подразделение»; в `order_audit` события создания заказа и перехода «Новый» → «В производстве». Рис. 29.

**6) Число заказов до и после ошибочной процедуры**

```sql
SELECT COUNT(*) count FROM orders;
CALL sp_create_order('000000002',1,99999,1);
SELECT COUNT(*) count FROM orders;
```

Назначение: проверить полный откат при нарушении внешнего ключа (изделия 99999 нет). Результат: ошибка FK `order_lines_ibfk_2`, `COUNT(*)` = 2 до и после; пустой заголовок заказа и событие триггера откатились. Рис. 30.

**7) Состояние счётчика ошибок и блокировки**

```sql
SELECT login,failed_attempts,blocked FROM users WHERE login='operator';
SELECT login,failed_attempts,blocked FROM users;
```

Назначение: контроль состояния после каждой попытки входа, после блокировки, перезапуска и снятия блокировки. Результат после третьей ошибки: operator — 3 ошибки, `blocked` = true. Рис. 21, 24.

**8) Проверка роли СУБД (под записью pp05_reader)**

Подключение задаётся переменной окружения (приложение при этом остановлено):

```powershell
$env:PP05_DB='Server=127.0.0.1;Port=33405;Database=pp05_v17;User ID=pp05_reader;Password=<учебный пароль роли>;Allow User Variables=true'
dotnet run -- --query checks.sql
Remove-Item Env:PP05_DB
```

```sql
SELECT CURRENT_USER(),CURRENT_ROLE();
SELECT COUNT(*) count FROM products;
UPDATE products SET name=name WHERE id=1;
```

Назначение: показать, что роль СУБД `pp05_read` разрешает чтение и запрещает запись. Результат: `CURRENT_USER()` = `pp05_reader@%`, `CURRENT_ROLE()` = `pp05_read`, `COUNT(*)` = 2, `UPDATE` отклонён: «UPDATE command denied to user 'pp05_reader'». Рис. 31. После проверки переменная `PP05_DB` удалена.

**9) Контрпример: прямое соединение таблиц норм**

```sql
SELECT SUM(n.norm*m.price+k.hours*o.rate_hour) wrong_unit_cost
FROM material_norms n
JOIN materials m ON m.id=n.material_id
JOIN operation_norms k ON k.product_id=n.product_id
JOIN operations o ON o.id=k.operation_id
WHERE n.product_id=1;
```

Назначение: показать, что соединение обеих таблиц норм по `product_id` перемножает строки (5 материалов × 3 операции = 15 строк): материалы повторяются 3 раза, операции — 5 раз. Ожидание: 3 × 5626,748 + 5 × 2981,5 = 31787,744 вместо 8608,248. Факт: `wrong_unit_cost` = 31787.744. `DISTINCT` исправлением не является. Запрос не сохранён в представления; `checks.sql` возвращён к рабочему запросу. Рис. 35.

**10) Проверка отказа при количестве 0**

Назначение: убедиться, что после запроса `POST /api/orders` с `quantity = 0` заказ не создан. Проверочный запрос к БД (через `checks.sql`) вернул `count` = 0. Рис. 16. В этот пункт нужно вписать точный текст запроса из вашего `checks.sql`, которым получен рис. 16.

**11) Удаление нового заказа № 25**

```sql
SELECT * FROM orders WHERE id=25;
SELECT * FROM order_audit WHERE order_id=25 ORDER BY id;
```

Назначение: проверить, что заказ удалён, а журнал сохранился (у `order_audit.order_id` нет внешнего ключа). Результат: первый запрос — пусто; второй — запись id = 30, order_id = 25, old_status = null, new_status «Новый». Рис. 34.

### 1.2. SQL внутри приложения и объектов БД

Эти команды выполняются кодом C# (`Calculations.cs`, `Users.cs`, `Program.cs`) и скриптом `objects.sql`. Пользовательский ввод передаётся только параметрами (`@id`, `@login` и т. д.), а не склейкой строк.

**Представление `v_product_cost`** — суммы материалов и операций считаются в двух отдельных подзапросах с `GROUP BY product_id` и только потом соединяются:

```sql
CREATE OR REPLACE VIEW v_product_cost AS
SELECT p.id,p.name,COALESCE(m.material_cost,0) material_cost,COALESCE(o.operation_cost,0) operation_cost
FROM products p
LEFT JOIN (SELECT n.product_id,SUM(n.norm*m.price) material_cost
           FROM material_norms n JOIN materials m ON m.id=n.material_id GROUP BY n.product_id) m ON m.product_id=p.id
LEFT JOIN (SELECT n.product_id,SUM(n.hours*o.rate_hour) operation_cost
           FROM operation_norms n JOIN operations o ON o.id=n.operation_id GROUP BY n.product_id) o ON o.product_id=p.id;
```

`LEFT JOIN` сохраняет изделие без связей, `COALESCE` заменяет отсутствие нормы нулём.

**Представление `v_order_cost`** — итог заказа по строкам (полное определение хранится в `objects.sql`).

**Расчёт итога заказа (`Calculations.OrderTotal`)** — суммирование по строкам, округление один раз до копеек:

```sql
SELECT ROUND(SUM(l.quantity*(v.material_cost+v.operation_cost)),2)
FROM order_lines l JOIN v_product_cost v ON v.id=l.product_id
WHERE l.order_id=@id
```

**Процедуры** (определения в `objects.sql`):
- `sp_create_order` — `START TRANSACTION`, вставка заголовка и строки, `COMMIT`; при ошибке обработчик делает `ROLLBACK`;
- `sp_change_status` — меняет статус заказа и при передаче в производство добавляет запись в `production_orders`;
- `sp_unblock` — сбрасывает `failed_attempts` в 0 и `blocked` в `false`.

**Триггеры:** `tr_order_created` (запись события создания заказа в `order_audit`), `tr_order_status` (запись перехода статуса).

**Вход и счётчик ошибок (`Users.Login`)** — всё внутри одной транзакции:

```sql
SELECT * FROM users WHERE login=@login FOR UPDATE
UPDATE users SET failed_attempts=0 WHERE id=@id
UPDATE users SET failed_attempts=@n,blocked=@blocked WHERE id=@id
```

`FOR UPDATE` блокирует строку, два одновременных запроса не теряют обновление счётчика. Третья ошибка подряд (`@n` ≥ 3) выставляет `blocked = true`.

**Добавление и изменение пользователя (`Users.Add`, `Users.Edit`):**

```sql
INSERT INTO users(login,password_hash,full_name,role,blocked)
VALUES(@login,@hash,@name,@role,@blocked)
SELECT LAST_INSERT_ID() id
UPDATE users SET login=@login,full_name=@name,role=@role,blocked=@blocked,
       failed_attempts=IF(@blocked,failed_attempts,0) [,password_hash=@hash] WHERE id=@id
```

Логин нормализуется (обрезка и нижний регистр); уникальность обеспечивает `UNIQUE` по `users.login` (ошибка MySQL 1062 переводится в сообщение «Пользователь с указанным логином уже существует.»). Пароль хранится как PBKDF2 со случайной солью; при пустом пароле в `Edit` прежний хеш не меняется.

**Импорт заказчиков (`Database.ImportCustomers`):** `INSERT IGNORE INTO customers ...` — повторный импорт не создаёт дубликатов благодаря первичному ключу.

## Доставка (дополнительные проверки)

| № | Ввод | Ожидание | Факт | Вывод |
| --- | --- | --- | --- | --- |
| Д1 | 120 кг; 1,2×0,8×0,9 м; 45 км | ГАЗель, 1500 + 45×45 = 3525 руб. | | |
| Д2 | 10 кг; 0,5×0,4×0,3 м; 12 км | Курьер, 350 + 22×12 = 614 руб. | | |
| Д3 | 12000 кг; 8×2×2 м; 900 км | Ж/д, 15000 + 40×900 = 51000 руб. | | |
| Д4 | высота 5 м | Отказ: нет подходящего транспорта, заказ не создан | | |
| Д5 | «Отменить доставку» | Статус «Отменён», доставка не входит в итог | | |
| Д6 | повторная отмена | Отказ | | |
| Д7 | чужой заказ (student) | 403 | | |
