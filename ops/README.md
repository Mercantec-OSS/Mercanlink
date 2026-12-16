# Mercanlink PostgreSQL

Den eksisterende API bruger fortsat den oprindelige database indtil et kontrolleret skift. Den almindelige docker-compose.yml kræver ML_LEGACY_PASSWORD i Dokploy eller en lokal .env. En eksisterende volume skal have sin nuværende kode. Skift først rollen i PostgreSQL ved rotation.

## Databaseportalen

Åbn [Databaser](https://db.mercanlink.dk), log ind med Mercantec Auth, og vælg **Åbn**. Adminer forbinder automatisk. Vælg **← Databaser** for at skifte database. **Log ud** afslutter kun den lokale portalsession.

Brugere med rollen `Admin` i Mercantec Auth kan åbne alle databaser i oversigten. Andre starter uden adgang. På [Adgang](https://db.mercanlink.dk/admin) vælger administratoren en database, søger efter en aktiv Auth-bruger på navn eller e-mail og vælger **Giv adgang**. **Fjern** tilbagekalder en særskilt tildeling fra næste forespørgsel. En igangværende SQL-kommando kan stadig afslutte. Administrators adgang følger rollen i Auth.

| Database | Offentlig PostgreSQL-port på Hetzner | Adgang i Adminer |
|---|---:|---|
| Mercanlink DEV | 20543 | Ejer af applikationsdatabasen |
| Mercanlink PROD | 20544 | Læsning |
| PostgreSQL Demo | 20432 | Læsning |
| Postgres Lab | 20434 | Læsning pr. aktiv booking |

Rettighederne gælder også for administratorer. Vedligeholdelsesdatabasen og databaseskabeloner er udeladt. Lab henter aktive bookinger fra `ml_portal.inventory`. Tildelinger følger databasens OID på Lab-serveren. Gennemgå Lab-tildelinger ved gendannelse eller udskiftning af hele klyngen. Nye PostgreSQL-porte kræver en post i `Catalog` i `ops/adminer/gate/Portal.cs`, et godkendt mål i `ops/adminer/index.php`, TLS, en afgrænset tjenesterolle og en adgangsregel i PostgreSQL.

### Drift af portalen

Dokploy kører `docker-compose.adminer.yml` separat. Cloudflare-tunnelen peger på 127.0.0.1:9304. Gatewayen validerer Mercantec Auth og kontrollerer brugerens identitet og rettigheder før videresendelse til Adminer på loopback. Genopret begge containere sammen, hvis gatewayen udskiftes. Brugerne logger ind igen efter genstart. Tildelingerne bevares.

- Sæt `AUTH_ISSUER`, `AUTH_AUDIENCE`, `AUTH_CLIENT_ID` og `ML_ADMIN_HOST` i Dokploy. Registrér portalens HTTPS-origin og den eksakte callback `https://db.mercanlink.dk/auth/callback` i Mercantec Auth. Brugeropslag foretages med den aktive administrators adgangstoken.
- Angiv `ML_DATABASE_HOST`, `ML_DEV_NETWORK`, `ML_PROD_NETWORK`, `ML_CA_FILE` og `ML_LAB_IP`. `ML_ADMIN_DEV_IP` og `ML_ADMIN_PROD_IP` skal matche databaseprojektets værdier. Portalen bruger private netværksadresser og verificerer PostgreSQL-certifikater. BigMachine skal tillade portalværtens private IP for de specifikke roller.
- Kør `ops/adminer/roles.sql` én gang som lokal DBA pr. instans. Sæt alle fire psql-variable `dev`, `prod`, `demo` og `lab` til false undtagen den valgte instans, som sættes til true. Vælg `appdb` for DEV og PROD, `pg_demo` for Demo og `postgres` for Lab. Opret først de almindelige applikationsroller for Mercanlink og bookingtabellerne for Lab. Brug `\password` til at sætte særskilte tilfældige koder.
- Under `ML_PORTAL_DIR` monteres `credentials/{dev,prod,demo,lab}.password` for de tilsvarende `ml_web_*`-roller og `demo-ca.crt` til Adminer. Kun gatewayen skal have `catalog.password` til `ml_web_catalog` og skriveadgang til `state`. Begræns filadgang til de respektive containerbrugere og hold hemmeligheder uden for Git.
- `state/access.db` er en separat SQLite-database med Auth-id for administrator og modtager, database-id, handling og tidspunkt. Tag en konsistent, beskyttet kopi med SQLite backup, og gennemgå tildelinger efter gendannelse. PostgreSQL-arkivet omfatter ikke denne fil.

## Direkte PostgreSQL-forbindelser

Eksterne SQL-klienter på TCP bruger fortsat særskilte personlige PostgreSQL-login. Tildelinger på hjemmesiden gælder kun i portalen. Ved spærring skal eventuelle direkte login håndteres separat.

| Miljø | DNS-navn | Port | Database | Rettighed |
|---|---|---:|---|---|
| DEV | mercanlink-db.mercantec.tech | 20543 | appdb | Ejer af applikationsobjekter |
| PROD | mercanlink-db.mercantec.tech | 20544 | appdb | Læsning |

Brug udleveret personligt brugernavn og en særskilt kode pr. miljø. Hent ca.crt fra administratoren gennem en betroet kanal. Kontrollér certifikatets SHA-256 før brug. Brug kun denne CA til Mercanlink-forbindelsen.

```text
Host=mercanlink-db.mercantec.tech;Port=20543;Database=appdb;Username=dev_navn;SSL Mode=VerifyFull;Root Certificate=C:\certs\ca.crt
```

Sæt koden med NpgsqlConnectionStringBuilder fra lokal sikker opbevaring. Brug port 20544 til PROD. Brug ikke produktionsintegrationer, rigtige beskeder eller delte medielagre ved lokal test med DEV. Efter import vil DEV indeholde rigtige data. Gennemgå aktive tokens og andre følsomme felter før adgang gives.

## Infrastruktur

Kør docker-compose.database.yml som separat Dokploy-stack. Begge services bruger private netværk uden dokploy-network. Angiv ML_DEV_NET og ML_PROD_NET som to ledige CIDR-net, ML_BIND som værtens private adresse, ML_DEV_GATEWAY og ML_PROD_GATEWAY som de verificerede NAT-adresser med /32. Vælg unikke ML_DEV_ADMIN og ML_PROD_ADMIN i Dokploy. ML_TLS og ML_ARCHIVE_DIR er absolutte mapper på værten. Kør issue-tls.sh med TLS-mappen og DNS-navnet. Beskyt CA-nøglen og gem en krypteret gendannelseskopi uden for serveren.

På Hetzner benyttes MainHost-proxyens direkte DNS-regel på 20544 og en portregel på 20543 til samme vært. Begge bruger Twingate til Dokploy. Fjernelse af den direkte DNS-regel kan påvirke begge miljøer. Bekræft efter netværksændringer, at kun de tilsigtede ruter tillader login, at VerifyFull virker, og at ukrypterede login afvises.

## Skift af database

Før import skal portalen lukkes for DEV og PROD. Notér aktive roller, spær personlige login med `provision.sh disable` og sæt de relevante tjenesteroller, herunder `ml_web_dev` og `ml_web_prod` på hver sin instans, til `NOLOGIN`. Afslut aktive forbindelser, og kontrollér at kun postgres kan logge ind. Genaktivér kun de tilsigtede roller med `ALTER ROLE … LOGIN` efter validering. Bevar eksisterende adgangskoder.

1. Kontrollér alle datakilder, aktive forbindelser og Neon-gren. Eksportér hver kilde med pg_dump -Fc med kompatibel version, direkte forbindelse og TLS. Opbevar eksporterne krypteret og brug kun beskyttet midlertidigt lager under import.
2. Kør bash ops/rehearse.sh neon.dump docker.dump. Scriptet sammenligner rækker og sekvenser fra to midlertidige gendannelser. Sammenlign også schema-only eksport, udvidelser og migrationshistorik. Afklar uoverensstemmelser før fortsættelse. Ingen automatisk overskrivning.
3. Afprøv import og rollback. Aftal driftsvindue. Stands API, integrationer, jobs og øvrige skrivninger, og gentag eksport samt afstemning. Bevar alle oprindelige volumes og kilder.
4. Sæt ML_CONTAINER til den nye PROD-container og ML_STAGE til prod. Kør bash ops/import.sh godkendt.dump import-prod. Scriptet kræver en tom instans uden andre aktive loginroller. Kontrollér resultatet mod kilden. Tag en ny fuld backup.
5. Opret adgang til ml_migrate med provision.sh service ml_migrate. Kør migrationsjobbet fra docker-compose.cutover.yml med begge Compose-filer og maintenance-profilen. Brug ML_PROD_NETWORK fra databaseprojektet, ML_CA_FILE og særskilte ML_API_CONNECTION og ML_MIGRATION_CONNECTION med Host=ml-prod, port 5432, SSL Mode=VerifyFull og Root Certificate=/etc/ml/ca.crt. Rollen ml_api må kun bruges af API'et.
6. Eksportér det validerede PROD med pg_dump -Fc. Gentag importen med ML_STAGE=dev, korrekt ML_CONTAINER og import-dev. Kontrollér indhold og uafhængighed. Kør aldrig en løbende synkronisering.
7. Aktivér ml_api, start backend med begge Compose-filer, og kontrollér API, logins, database og Discord før driften åbnes. Undgå parallelle gamle og nye baggrundsjobs. Hvis den gamle db-container stadig kører, skal den holdes isoleret fra nye skrivninger.
8. Før nye skrivninger kan den gamle stack genstartes med den oprindelige konfiguration. Efter nye skrivninger kræver tilbagerulning en ny eksport og afstemning. Slet aldrig den gamle volume som del af skiftet.

## Roller og tests

Kør som OS-brugeren postgres i hver af de nye containere. Kommandoerne tilføjer ikke en fælles udviklerkonto.

```sh
docker exec -u postgres "$ML_CONTAINER" provision.sh roles
docker exec -it -u postgres "$ML_CONTAINER" provision.sh add dev_navn
docker exec -u postgres "$ML_CONTAINER" provision.sh disable dev_navn
```

Brug service ml_api eller service ml_migrate i stedet for add til tjenestekonti. Ved spærring skal begge instanser opdateres. Test DEV med DDL i en transaktion og rollback. Kontrollér, at PROD tillader SELECT og afviser DDL og DML. ops/test-db.sh disposable er kun til en tom lokal testinstans med CONNECTOR_CIDR=127.0.0.1/32.

## Backup og gendannelse

Vault er en særskilt SFTP-container på en anden vært med privat VAULT_BIND. Opret en unik Ed25519-værtsnøgle i keys/host og læg kun backupklientens offentlige nøgle i keys/authorized_keys. Brug docker compose i ops/vault. På databaseværten lægges den private nøgle i client, den verificerede værtsnøgle i known_hosts og en tilfældig krypteringskode i cipher under ML_ARCHIVE_DIR. Kør archive-config.sh med mappe og privat SFTP-vært. Gem nøgler og konfiguration adskilt fra arkivet.

Aktivér ML_ARCHIVE=true. Kør backup.sh stanza-create, check, --type=full backup og info som postgres i PROD. Kontrollér pg_stat_archiver. Arkivet har 30 dages retention og archive_timeout på 300 sekunder. En afbrudt arkivering stopper ikke appen. Hold øje med ophobet WAL og diskplads.

Læg maintenance.sh, backup-cycle.sh, restore-check.sh og issue-tls.sh i en privat mappe med tls og maintenance.env. Sæt ML_CONTAINER, ML_ARCHIVE_DIR, ML_STATE_DIR og ML_HOSTNAME. ML_ALERT_URL er et valgfrit webhook til JSON-alarm. Uden webhook skriver fejl til syslog med user.crit. Kontrollér levering med en aftalt modtager.

- Kør maintenance.sh backup hvert minut. Der kontrolleres arkivfejl og forsinkelse. pgBackRest check kører normalt hvert fjerde minut. Der tages daglig differensbackup og fuld backup søndag.
- Kør maintenance.sh tls dagligt. Begge certifikater fornyes med 30 dages margin.
- Kør maintenance.sh restore månedligt. Testen bruger et nyt navngivet gendannelsespunkt i en separat instans uden port eller produktionsvolume. Tilpas ML_RESTORE_SIZE og RAM ved vækst. Ved reelt nedbrud skal en ny tom volume gendannes med pgBackRest restore til det valgte tidspunkt. Validér før trafik åbnes.
- Målet er højst 15 minutters datatab. Ved fejl fortsætter skrivninger, og tabet kan overstige målet. Test alarmvejen, overvåg cron eksternt, og bekræft gendannelse efter den endelige import.
