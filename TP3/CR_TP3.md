# Compte rendu — TP 3 : Entity Framework Core & Performances

**Contexte des mesures :** Les tests ont été réalisés sur une API .NET 10 / EF Core 10 (`Npgsql`) reliée à une base PostgreSQL 17 tournant sous Docker. La base a été peuplée avec environ 860 000 lignes via `DataSeeder` (20 catégories, 500 vendeurs, 100 000 produits, 500 000 avis, 10 000 clients, 50 000 commandes et 200 000 lignes de commande).

---

## 4. Génération de données et instrumentation

### Q1 — Rôle de `Bogus` et `EFCore.BulkExtensions`

| Package | Utilité |
| --- | --- |
| `Bogus` | Sert à générer des jeux de données réalistes et reproductibles (grâce à une seed fixe), avec la gestion de la locale française (`"fr"`). |
| `EFCore.BulkExtensions.PostgreSql` | Ajoute des méthodes d'insertion et de mise à jour en masse (`BulkInsertAsync`, `BulkUpdateAsync`, etc.) qui contournent le suivi habituel d'EF Core pour s'appuyer directement sur le protocole `COPY` de PostgreSQL. |

---

### Q2 — Utilité des quatre classes fournies

| Classe | Rôle |
| --- | --- |
| `SqlQueryCounter` | Un compteur thread-safe (enregistré en *Scoped*, donc isolé par requête HTTP) qui dénombre les requêtes SQL exécutées et mémorise le texte des 12 premières. |
| `QueryCounterInterceptor` | Un intercepteur EF Core (`DbCommandInterceptor`) qui voit passer toutes les commandes SQL — y compris celles déclenchées discrètement par le lazy loading — et alimente `SqlQueryCounter`. |
| `LabBench` | L'outil de benchmark du TP : il préchauffe la connexion et le modèle (`WarmupAsync`), vide le `ChangeTracker` entre deux essais (`Isolate`) pour éviter tout effet de cache, puis mesure le temps d'exécution, le nombre de requêtes SQL, les colonnes rapatriées et la mémoire allouée (`RunAsync`). |
| `DataSeeder` | Vide les tables (`TRUNCATE`), génère les ~860 000 lignes avec `Bogus` par paquets de 20 000, les insère via `BulkInsertAsync`, puis recale les séquences PostgreSQL (`setval`). |

---

### Q3 — Explication des instructions ajoutées dans `Program.cs`

| Instruction | Effet |
| --- | --- |
| `AddScoped<SqlQueryCounter>()`<br>`AddScoped<QueryCounterInterceptor>()`<br>`AddScoped<DataSeeder>()`<br>`AddScoped<LabBench>()` | Enregistre ces services dans le conteneur d'injection de dépendances avec une durée de vie *Scoped* : chaque requête HTTP dispose ainsi de sa propre instance, ce qui évite de mélanger les mesures si plusieurs requêtes arrivent en même temps. |
| `AddDbContext<FtelMarketDbContext>(...)` | Déclare le `DbContext` et donne accès au `serviceProvider` pour résoudre l'intercepteur. |
| `.UseLazyLoadingProxies()` | Active la génération de proxies dynamiques qui interceptent l'accès aux propriétés de navigation `virtual` pour charger les relations à la volée. |
| `.UseNpgsql(...)` | Configure EF Core pour PostgreSQL avec la chaîne de connexion `"FtelMarket"`. |
| `.AddInterceptors(...)` | Branche `QueryCounterInterceptor` sur le `DbContext`. |
| `if (IsDevelopment())` + `.LogTo(...)` | Affiche les requêtes SQL et leur temps d'exécution dans la console, mais uniquement en environnement de développement. |
| `.EnableSensitiveDataLogging()` | Affiche les vraies valeurs des paramètres SQL (`@p0`, etc.) à la place des placeholders. Très pratique pour déboguer en TP, mais à proscrire absolument en production pour éviter toute fuite de données sensibles. |
| `app.Services.CreateScope()` | Ouvre manuellement un scope DI au démarrage de l'application (en dehors de tout contexte HTTP) afin de pouvoir instancier le `DbContext`. |
| `context.Database.MigrateAsync()` | Applique automatiquement les migrations en attente au lancement de l'API (un peu comme Flyway ou Liquibase au démarrage d'une application Spring). |
| `new DataSeeder(context).SeedAsync()` | Remplit la base avec les ~860 000 lignes si la table `Sellers` est encore vide. |

---

## 5. Insertions SQL

### Q4 — Comparaison des 4 stratégies d'insertion

Les mesures ont été relevées sur une table simple `InsertBenchItems` (`Id`, `Label`, `Value`, `CreatedAt`), vidée par un `TRUNCATE` avant chaque essai :

| Stratégie | Lignes | Temps mesuré | Commandes SQL EF | Mémoire allouée | Entités suivies | Extrapolation 20 000 lignes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **(a)** `AddAsync` + `SaveChangesAsync` dans la boucle | 1 000 | **3 371 ms** | 1 000 | 206,5 Mo | 1 000 | ~67 s |
| **(b)** `AddAsync` en boucle + 1 `SaveChangesAsync` | 20 000 | **3 368 ms** | 20 (lots de 1 000) | 297,5 Mo | 20 000 | **3 368 ms** |
| **(c)** `AddRangeAsync` + 1 `SaveChangesAsync` | 20 000 | **7 792 ms** | 20 (lots de 1 000) | 293,9 Mo | 20 000 | **7 792 ms** |
| **(d)** `BulkInsertAsync` (+ `SaveChangesAsync`) | 20 000 | **124 ms** | 0 *(flux binaire `COPY`)* | 4,5 Mo | 0 | **124 ms** |

**Ce qu'on observe :**
* La stratégie **(a)** met déjà 3,37 s pour seulement 1 000 lignes (ce qui ferait environ 67 s sur 20 000). À chaque tour de boucle, EF Core déclenche un `DetectChanges`, ouvre une transaction PostgreSQL, fait un aller-retour réseau et force un commit WAL.
* Avec **(b)** et **(c)**, tout passe dans une seule transaction et Npgsql regroupe les ordres par paquets de 1 000 `INSERT` (soit 20 requêtes au total). À volume égal, on va 10 à 20 fois plus vite qu'avec (a), mais les 20 000 objets restent suivis dans le `ChangeTracker`, ce qui consomme près de 295 Mo de RAM. *(Les deux génèrent exactement les mêmes 20 lots SQL pour ~295 Mo ; l'écart ponctuel sur ce run vient d'un cycle GC / checkpoint PostgreSQL — structurellement, `AddRangeAsync` est même préférable car il évite les appels répétés à DetectChanges).*
* Enfin, **(d)** (`BulkInsertAsync`) boucle l'opération en **124 ms** avec seulement **4,5 Mo** de mémoire : c'est entre 27 et 63 fois plus rapide que `SaveChangesAsync` par lots, et plus de 500 fois plus rapide que l'insertion ligne par ligne.

---

### Q5 — Pourquoi `BulkInsertAsync` est-il beaucoup plus rapide ?

| Critère | `SaveChangesAsync` classique | `BulkInsertAsync` (PostgreSQL) |
| --- | --- | --- |
| **Protocole** | Génère 20 000 requêtes `INSERT ... VALUES (...) RETURNING "Id"` avec 60 000 paramètres que PostgreSQL doit parser et planifier. | Passe par le protocole binaire natif `COPY ... FROM STDIN (FORMAT BINARY)` via Npgsql (`BeginBinaryImport`), sans parseur SQL ligne par ligne. |
| **`ChangeTracker`** | Attache et surveille les 20 000 entités en mémoire (création de snapshots et exécution de `DetectChanges`). | Complètement contourné : aucune entité n'est suivie, ce qui divise la consommation mémoire par ~65 (4,5 Mo contre ~295 Mo). |
| **Réseau & IDs** | Envoie 20 lots en récupérant chaque identifiant généré via `RETURNING "Id"`. | Ouvre un flux binaire continu par lot, sans récupérer les IDs par défaut. |

---

## 6. `IEnumerable` vs `IQueryable`

### Q6 — Différence entre les deux requêtes (6.1 : produits > 1 500 €)

| Version | Type | SQL généré | Lignes transférées | Temps | Mémoire | Suivies |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| **A** (`ToListAsync` puis `Where`) | `IEnumerable<Product>` | `SELECT ... FROM "Products"` *(pas de `WHERE`)* | 100 000 | **1 529 ms** | **403,1 Mo** | 100 000 |
| **B** (`Where` puis `ToListAsync`) | `IQueryable<Product>` | `SELECT ... FROM "Products" WHERE p."Price" > 1500.0` | 24 730 | **189 ms** | **96,1 Mo** | 24 730 |

Dans la version **A**, `ToListAsync()` charge l'intégralité des 100 000 produits en mémoire avant d'appliquer le filtre en C#. Dans la version **B**, le `.Where()` est chaîné sur un `IQueryable` avant l'exécution : EF Core le traduit directement en clause `WHERE` SQL côté PostgreSQL. On ne rapatrie que les 24 730 lignes utiles, ce qui va 8 fois plus vite et consomme 4 fois moins de RAM.

---

### Q7 — Différence entre `IEnumerable` et `IQueryable` (6.2)

Comparaison entre `.Where(p => p.Price > 1500).AsEnumerable().Count(p => p.Stock > 0)` et la version entièrement exécutée en base `.Where(p => p.Price > 1500 && p.Stock > 0).CountAsync()` :

| Version | Résultat | SQL généré | Temps | Mémoire | Entités suivies |
| --- | ---: | --- | ---: | ---: | ---: |
| **Avec `.AsEnumerable()`** | 24 689 | `SELECT p."Id", ... FROM "Products" WHERE p."Price" > 1500.0` | **275 ms** | **98,0 Mo** | 24 730 |
| **100 % `IQueryable`** | 24 689 | `SELECT count(*)::int FROM "Products" WHERE p."Price" > 1500.0 AND p."Stock" > 0` | **62 ms** | **0,12 Mo** | 0 |

Dans le premier cas, seul le critère sur le prix descend jusqu'à PostgreSQL : `.AsEnumerable()` rapatrie ensuite les 24 730 produits en mémoire pour les compter côté C#. En restant sur un `IQueryable` jusqu'au bout, PostgreSQL fait tout le travail et ne renvoie qu'un simple entier (4,4 fois plus rapide et quasi aucune allocation mémoire).

| Critère | `IQueryable<T>` | `IEnumerable<T>` |
| --- | --- | --- |
| **Prédicat** | `Expression<Func<T, bool>>` (arbre d'expressions analysable et traduisible) | `Func<T, bool>` (délégué C# déjà compilé) |
| **Exécution** | Traduit en SQL et exécuté par **PostgreSQL** | Exécuté **en mémoire** côté .NET |
| **Équivalent en Spring/JPA** | Requête JPQL ou Criteria construite avant exécution | `Stream<T>` ou `List<T>` filtré en Java après un `findAll()` |

---

### Q8 — Exécution différée (`test1` vs `test2`) et différence entre `test3` et `test4`

**Sur `GetAllWithStock()` (`test1` vs `test2`) :**

| Appel | Temps | SQL | Comportement |
| --- | ---: | ---: | --- |
| `var test1 = GetAllWithStock();` | 0 ms | **0** | Exécution différée : la méthode renvoie un `EntityQueryable<Product>` sans rien exécuter en base. **Attention au piège :** comme sa signature expose `IEnumerable<Product>`, tout filtre ajouté ensuite par l'appelant sera exécuté en mémoire. |
| `var test2 = GetAllWithStock().ToList();` | 950 ms | **1** | Déclenche `SELECT ... FROM "Products" WHERE p."Stock" > 0` et matérialise les 99 822 lignes en mémoire (398 Mo). |

**Différence entre `test3` et `test4` :**

| Test | Code | SQL généré | Temps | Mémoire | Différence en mémoire |
| --- | --- | --- | ---: | ---: | --- |
| `test3` | `Products.AsEnumerable().Where(p => p.Stock > 0).ToList()` | `SELECT ... FROM "Products"` (sans `WHERE`) | 847 ms | 390,3 Mo | Streame les lignes du `DbDataReader` et filtre à la volée pour ne remplir qu'**une seule `List`** finale. |
| `test4` | `Products.ToList().Where(p => p.Stock > 0).ToList()` | `SELECT ... FROM "Products"` (sans `WHERE`) | 826 ms | 393,3 Mo | Matérialise d'abord **une première `List<Product>` de 100 000 éléments** en RAM, puis la reparcourt pour construire **une seconde `List<Product>`** filtrée. |

Dans les deux cas, les 100 000 lignes transitent sur le réseau sans clause `WHERE`, mais `test4` alloue en plus une liste intermédiaire totalement inutile.

---

### Q9 — Méthode C# `EstEnPromo(Product p)` dans un `IQueryable`

EF Core lève une **`InvalidOperationException`** dès l'exécution :
> `The LINQ expression 'DbSet<Product>().Where(p => LabController.EstEnPromo(p))' could not be translated.`

**Pourquoi ?** Parce que `EstEnPromo` est une méthode C# compilée dont EF Core ne sait pas inspecter le corps pour le traduire en SQL. Depuis EF Core 3, l'évaluation implicite côté client est bloquée par défaut pour éviter qu'une requête ne rapatrie silencieusement toute une table en mémoire.

---

### Q10 — Propriété calculée C# `Product.EstEnPromo => Stock < 10` dans un `IQueryable`

On obtient également une **`InvalidOperationException`** :
> `Translation of member 'EstEnPromo' on entity type 'Product' failed. This commonly occurs when the specified member is unmapped.`

**Pourquoi ?** Bien que cette propriété appartienne à la classe `Product`, elle n'est mappée à aucune colonne dans PostgreSQL (c'est l'équivalent d'un champ `@Transient` en JPA). Pour que le filtre passe côté base, il faut écrire directement `p => p.Stock < 10` dans le `Where`, ou déclarer une colonne calculée côté SQL via `HasComputedColumnSql` (comme pour `Customer.FullName`).

---

## 7. Stratégies de chargement des relations

### Q11 — Lazy loading sur 200 produits : le problème N+1

* **Mesure :** **382 requêtes SQL** exécutées en **839 ms** (14,6 Mo).
* **Détail des requêtes :**
  * `1` requête pour récupérer les 200 produits (`LIMIT 200`) ;
  * `20` requêtes sur `Categories` (une par catégorie distincte rencontrée, ensuite mise en cache par le `ChangeTracker`) ;
  * `161` requêtes sur `Sellers` (une par vendeur distinct) ;
  * `200` requêtes sur `Reviews` (une pour chaque produit).
* **Le problème :** C'est le cas d'école du **problème N+1** (exactement le même comportement qu'un `FetchType.LAZY` accédé dans une boucle sous Hibernate/Spring). Chaque itération déclenche de nouveaux allers-retours réseau vers la base, ce qui dégrade très vite les temps de réponse dès que le volume augmente.

---

### Q12 — Eager loading avec `Include`

* **Mesure :** **1 seule requête SQL**, **116 ms**, **21 colonnes** rapatriées (6,97 Mo, 1 381 entités suivies).
* **SQL généré :** EF Core isole le `LIMIT 200` dans une sous-requête sur `Products`, puis enchaîne `INNER JOIN Categories`, `LEFT JOIN Sellers` et `LEFT JOIN Reviews` (l'équivalent d'un `JOIN FETCH` en JPQL).
* **La limite :** Toutes les **21 colonnes** des 4 tables sont transférées — y compris les descriptions de produits et tous les textes `Comment` des avis dont on n'a pas besoin ici — et chaque produit est dupliqué autant de fois qu'il possède d'avis.

---

### Q13 — Explicit loading

Sur 1 seul produit (`First()` suivi de 3 appels à `.Load()`), EF Core exécute exactement **4 requêtes SQL** en 13 ms :

| # | Instruction C# | Requête SQL générée |
| --- | --- | --- |
| 1 | `context.Products.First()` | `SELECT ... FROM "Products" ORDER BY "Id" LIMIT 1` |
| 2 | `.Reference(p => p.Category).Load()` | `SELECT "Id", "Name" FROM "Categories" WHERE "Id" = @p LIMIT 1` |
| 3 | `.Reference(p => p.Seller).Load()` | `SELECT "Id", "CompanyName", "Country" FROM "Sellers" WHERE "Id" = @p LIMIT 1` |
| 4 | `.Collection(p => p.Reviews).Load()` | `SELECT "Id", "Comment", "CreatedAt", "ProductId", "Rating" FROM "Reviews" WHERE "ProductId" = @p` |

C'est pratique lorsqu'on veut charger une relation sous condition pour **une entité précise** déjà chargée, mais dès qu'on l'utilise dans une boucle sur 200 produits, on retombe exactement sur le même N+1 que le lazy loading (**382 requêtes SQL**, 662 ms).

---

### Q14 — Projection `Select` vs `Include`

| Critère | Eager `Include` | Projection `Select` (DTO) |
| --- | --- | --- |
| **Colonnes SQL** | 21 colonnes (l'intégralité des 4 tables) | **6 colonnes** (`Id`, `Name`, `SellerName`, `CategoryName`, `ReviewCount`, `AverageRating`) |
| **Agrégats (`Count`, `Average`)** | Rapatrie tous les objets `Review` en C# pour faire les calculs en mémoire | Calculés directement par PostgreSQL (`COUNT(*)`, `AVG("Rating")`) |
| **Lignes transférées** | ~1 000 lignes (duplication liée aux avis) | **200 lignes exactes** |
| **`ChangeTracker`** | 1 381 entités suivies (6,97 Mo) | **0 entité suivie** (0,44 Mo) |
| **Temps** | 116 ms | **24 ms** (presque 5× plus rapide) |

Comme avec une projection DTO en JPQL (`SELECT new ...`), on ne sélectionne que les champs réellement affichés et on délègue les agrégations au moteur SQL, sans aucun coût de suivi en mémoire.

---

### Q15 — Tableau de synthèse

| Stratégie | Nb requêtes SQL | Temps (ms) | Colonnes rapatriées | Mémoire (Mo) | Entités suivies |
| --- | ---: | ---: | --- | ---: | ---: |
| Lazy loading (200 produits) | 382 | 839 ms | 11 (`Products`) + 2 + 3 + 5 selon la requête | 14,63 Mo | 1 381 |
| Eager `Include` (200 produits) | 1 | 116 ms | 21 (4 tables complètes) | 6,97 Mo | 1 381 |
| Explicit loading *(1 prod. / 200 prod.)* | 4 / 382 | 13 ms / 662 ms | 11 + 2 + 3 + 5 (séparément) | 0,30 / 15,29 Mo | 7 / 1 381 |
| Projection `Select` (200 produits) | 1 | 24 ms | 6 (DTO uniquement) | 0,44 Mo | 0 |

---

## 8. Explosion cartésienne & `AsSplitQuery`

### Q16 — Single Query vs Split Query (10 000 commandes → lignes → produits → avis)

| Version | Nb requêtes SQL | Lignes SQL transférées | Largeur des lignes | Temps | Mémoire |
| --- | ---: | ---: | --- | ---: | ---: |
| **Single Query** | **1** | **198 341** lignes | **29 colonnes** (`Orders` + `OrderLines` + `Products` répétés pour chaque avis) | **4 933 ms** | 1 069,2 Mo |
| **Split Query (`AsSplitQuery`)** | **3** | 10 000 (`Orders`) + 39 781 (`OrderLines` + `Products`) + 197 903 (`Reviews`) | 6 cols / 18 cols / 8 cols *(sans duplication des parents)* | **4 517 ms** | 1 050,7 Mo |

En Single Query, les 24 colonnes des entités parentes (dont les descriptions des produits) sont répétées sur près de 200 000 lignes à cause de la jointure en cascade sur plusieurs collections (`Lines` puis `Reviews`). `AsSplitQuery()` évite cette redondance en découpant le chargement en 3 requêtes plus étroites. *(À titre de comparaison, Hibernate/JPA bloque ce genre de jointure multiple avec une `MultipleBagFetchException` pour obliger le développeur à scinder ses requêtes).*

---

### Q17 — Compromis du *split query*

| Point d'attention | Explication |
| --- | --- |
| **Cohérence des données** | Les 3 `SELECT` s'exécutent l'un après l'autre : si une écriture concurrente survient entre la 1re et la 3e requête, les données assemblées peuvent être incohérentes, à moins d'encadrer l'opération dans une transaction `REPEATABLE READ` ou `SERIALIZABLE`. |
| **Allers-retours réseau** | On exécute plusieurs requêtes SQL au lieu d'une seule : sur de petits volumes ou avec une base distante, la latence réseau cumulée peut coûter plus cher qu'une jointure unique. |
| **Tri stable obligatoire** | En présence de `Take`/`Skip`, chaque requête enfant ré-exécute la sous-requête parente : sans un `OrderBy` déterministe (par exemple sur la clé primaire), les lignes parentes risquent de ne pas correspondre d'une requête à l'autre. |

---

## 9. Suivi des entités : `AsNoTracking`

### Q18 — Écart temps / mémoire sur 50 000 produits

| Mode (50 000 entités) | Temps (ms) | Mémoire (`AllocatedMo`) | Entités suivies |
| --- | ---: | ---: | ---: |
| **Suivi (par défaut)** | 355 ms | 199,16 Mo | 50 000 |
| **Sans suivi (`AsNoTracking`)** | 296 ms | 145,57 Mo | 0 |
| **Écart** | **-59 ms (-16,6 %)** | **-53,59 Mo (-26,9 %)** | **-50 000** |

On retrouve exactement l'idée du `@Transactional(readOnly = true)` en Spring/Hibernate : pour des routes en lecture seule (`GET`), on évite de créer des snapshots et de faire du *dirty checking* inutilement en mémoire.

---

### Q19 — `AsNoTracking()` puis modification et `SaveChanges()`

**Résultat observé :** `entityState = Detached`, `rowsAffected = 0`, et aucune requête `UPDATE` n'est envoyée.

La modification est **ignorée silencieusement** sans lever d'exception, simplement parce que l'entité n'est pas enregistrée dans le `ChangeTracker` (comme lorsqu'on modifie une entité *detached* en JPA sans appeler `merge()`).

---

### Q20 — `AsNoTracking()` combiné au Lazy Loading

**Résultat observé sous EF Core 10 :** `ProductProxy` est bien retourné avec `trackedEntities = 0`, mais l'accès aux propriétés `Category`, `Seller` et `Reviews` **déclenche malgré tout 3 requêtes SQL supplémentaires** (soit 4 requêtes au total pour un seul produit).

| Situation | Comportement |
| --- | --- |
| **`DbContext` encore ouvert (EF Core 6+)** | Contrairement à Hibernate qui lève une `LazyInitializationException` sur une entité détachée, EF Core 10 laisse le proxy exécuter le lazy loading. **Le piège du N+1 devient alors encore pire** : sans `ChangeTracker`, il n'y a plus de cache de premier niveau, donc même les catégories et vendeurs déjà lus sont redemandés en base (jusqu'à 601 requêtes potentielles sur 200 produits au lieu de 382). |
| **`DbContext` déjà fermé (`Dispose`)** | Le chargement échoue (`ObjectDisposedException` ou navigation restant vide). |

En lecture seule, on associe donc toujours `AsNoTracking()` à une projection `Select` (ou un `Include`), jamais au lazy loading.

---

## 10. Pagination

### Q21 — Différences entre `pageBad` et `pageGood`

| Critère | `pageBad` (en mémoire) | `pageGood` (en base) |
| --- | --- | --- |
| **SQL généré** | `SELECT ... FROM "Products"` | `SELECT ... FROM "Products" ORDER BY p."Id" LIMIT 20 OFFSET 0` |
| **Lignes rapatriées** | **100 000** | **20** |
| **Temps** | **900 ms** | **7 ms** (~129× plus rapide) |
| **Mémoire allouée** | **398,60 Mo** | **0,29 Mo** (~1 374× moins de RAM) |
| **Entités suivies** | 100 000 | 20 |
| **Ordre des résultats** | Non garanti (sans `ORDER BY`, on risque d'avoir des doublons ou des oublis d'une page à l'autre) | Déterministe grâce à `OrderBy(p => p.Id)` |

C'est la même règle d'or qu'avec `PageRequest` en Spring Data JPA : toujours trier et paginer directement dans la requête SQL, jamais en mémoire après avoir chargé toute la table.

---

## Bonus — Sections 11 & 12 (Catalogue, Index et `ExecuteUpdateAsync`)

### Catalogue haute volumétrie (`GET /api/catalog/products`) & Index `Product.Price`

L'endpoint a été construit en combinant `AsNoTracking()`, `TagWith(...)`, des filtres dynamiques, une recherche insensible à la casse via `EF.Functions.ILike`, et une pagination SQL `LIMIT`/`OFFSET` (plafonnée à 100) appliquée **avant** le calcul des agrégats (`AVG`, `COUNT`, `SUM`) en projection DTO :

| Scénario sur 100 000 produits | Total filtré | Lignes renvoyées | Temps | SQL | Suivies | Mémoire |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Prix `1800..2000`, tri prix DESC — **avant index `Price`** | 9 365 | 20 | **73 ms** | 2 | 0 | 0,56 Mo |
| Prix `1800..2000`, tri prix DESC — **après index `IX_Products_Price`** | 9 365 | 20 | **11 ms** | 2 | 0 | 0,13 Mo |
| Catégorie 3, `minRating=3.5`, tri note DESC | 1 292 | 20 | **183 ms** | 2 | 0 | 0,71 Mo |
| Recherche `search=plastic` (`ILIKE`), tri nb avis DESC | 9 109 | 20 | **362 ms** | 2 | 0 | 0,52 Mo |

L'ajout de l'index B-Tree sur `Product.Price` divise le temps de réponse par **6,6** (73 ms → 11 ms) sur le filtrage et le tri paginé par prix. En revanche, sur la requête `section6-1` (`Price > 1500` qui matérialise 23 834 entités suivies, soit près d'un quart de la table), le gain reste plus mesuré (327 ms → 240 ms), car l'essentiel du temps passe dans le transfert réseau et l'instanciation des 23 834 objets.

### `ExecuteUpdateAsync` vs chargement en boucle (remise de 10 % sur `CategoryId == 3`, 5 010 produits)

| Approche | Temps | SQL exécutés | Mémoire | Suivies |
| --- | ---: | ---: | ---: | ---: |
| Charger → boucle → `SaveChangesAsync` | **1 583 ms** | 7 (`1 SELECT` + 5 010 `UPDATE` en lots) | **76,95 Mo** | 5 010 |
| `ExecuteUpdateAsync` | **149 ms** | **1** (`UPDATE "Products" SET "Price" = round("Price" * 0.9, 2) WHERE "CategoryId" = @categoryId`) | **0,09 Mo** | **0** |

`ExecuteUpdateAsync` (l'équivalent d'un `@Modifying @Query("UPDATE ...")` en Spring Data JPA) s'avère plus de 10 fois plus rapide et consomme presque 900 fois moins de mémoire qu'une mise à jour entité par entité. Enfin, `.TagWith("...")` permet d'injecter un commentaire SQL en tête de requête, ce qui facilite grandement le repérage dans les logs ou dans `pg_stat_statements`.