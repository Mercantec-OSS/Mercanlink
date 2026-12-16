# Mercanlink PostgreSQL

## Produktion på Dokploy

`docker-compose.yml` kører API, Discord og baggrundsjobs mod `ml-prod:5432/appdb` med rollen `ml_api`. Databasen og dens backup kører i den selvstændige stack fra `docker-compose.database.yml`. Kun backend i applikationsstacken kobles til det private PROD-netværk. Frontend kalder API'et gennem nginx. DEV bruges særskilt til udvikling.

- Angiv `ML_PROD_NETWORK` med PROD-netværkets fulde Docker-navn og `ML_CA_FILE` med værtsstien til CA-certifikatet. Backend monterer certifikatet skrivebeskyttet og validerer servernavnet med VerifyFull.
- Aktivér `ml_api` med `provision.sh service ml_api` på PROD. Gem den samme tilfældige hex-kode som `ML_API_PASSWORD` i Dokploy. Compose opbygger selv `DEFAULT_CONNECTION`. Fjern gamle forbindelsesstrenge fra Dokploy. Automatiske skemaændringer og seeding er slået fra.
- Angiv `ML_MINIO_IMAGE` med det versionslåste serverimage, som indeholder både `mc` og `curl`. Produktionsværten har en kopi af det kørende image i `~/mercanlink-db/snapshots/minio-20250907.tar.gz`. Ved flytning skal du kontrollere den tilhørende SHA-256 og indlæse arkivet med `docker image load -i` før deploy. Brug de eksisterende `MINIO_ROOT_USER` og `MINIO_ROOT_PASSWORD` fra Dokploy. Bevar MinIO-volumen.
- Deploy med `docker compose up -d --build`. Tjek backendens `/health` på port 9301, en offentlig API-læsning og TLS-sessionen for `ml_api` i PROD. Frontendens egen `/health` tester kun nginx.

Ved skemaændringer aktiveres `ml_migrate` særskilt. Sæt `ML_MIGRATION_PASSWORD` midlertidigt i det beskyttede vedligeholdelsesmiljø sammen med `ML_CA_FILE` og `ML_PROD_NETWORK`. Kør `docker compose -f docker-compose.cutover.yml --profile maintenance run --rm --build migrate`. Deaktivér migreringsrollen efter kontrol. API'et har ingen migreringskode.

## Mercantec Data Studio

Klik på en tabelcelle for at se eller rette værdien. Blyanten åbner hele rækken. **Nulstil** gendanner feltets tidligere værdi, og **Sæt til NULL** fjerner værdien helt. Gem med **Ctrl+Enter** eller **⌘+Enter**. Kun ændrede felter sendes. Hvis en anden allerede har gemt rækken, kan du kopiere din kladde, før du vælger **Hent seneste**. SQL-resultater kan læses og kopieres.

Vælg solen ved din profil for at skifte til lyst tema. Månen skifter tilbage til mørkt tema. Valget gemmes i browseren i et år og gælder også SQL-editoren. Markeringer, kladder og resultater bevares ved temaskift.

Åbn [Data Studio](https://db.mercantec.tech), log ind med Mercantec Auth og vælg et projekt. Åbn en database direkte fra projektet eller via **Databaser**. Skift database fra menuen i venstre side, eller vælg **Databaser** i toppen. **Log ud** afslutter kun den lokale portalsession.

På [Adgang](https://db.mercantec.tech/admin) vælger en administrator databasen, søger efter en aktiv bruger i Mercantec Auth og vælger **Giv adgang**. Vælg **Kun læsning** (standard) eller **Redigering** og bekræft. Hver invitation gælder én bruger og én database. Den sender ingen mail. Brug **Skift** for at ændre niveauet og **Fjern** for at tilbagekalde adgangen. Ændringer gælder fra næste forespørgsel. En igangværende SQL-kommando kan stadig afslutte.

- **Kun læsning** giver adgang til visning, læseforespørgsler og eksport. En separat PostgreSQL-rolle og en skrivebeskyttet transaktion beskytter data.
- **Redigering** giver også mulighed for at indsætte, rette, slette og importere rækker samt køre SQL, der ændrer data. Kun DEV tillader ændringer af tabeller og skemaer i Data Studio.
- **Admin** i Mercantec Auth har altid fuld adgang til DEV og mindst læseadgang til alle øvrige databaser. Under **Min adgang** kan en administrator selv slå redigering til og fra uden for DEV. En tildeling til sig selv kræver fortsat Admin-rollen. Andre brugere starter uden adgang. Manuelt oprettede login og ejerskab i Postgres Lab styres separat.

| Database | Offentlig PostgreSQL-port på Hetzner | Omfang ved redigering i Data Studio |
|---|---:|---|
| Mercanlink DEV | 20543 | Ejer af applikationsdatabasen |
| Mercanlink PROD | 20544 | Rækker |
| PostgreSQL Demo | 20432 | Rækker |
| Postgres Lab | 20434 | Rækker pr. aktiv booking |

Rettighederne gælder også for administratorer. Vedligeholdelsesdatabasen og databaseskabeloner er udeladt. Lab henter aktive bookinger fra `ml_portal.inventory`. Tildelinger følger databasens OID på Lab-serveren. Gennemgå Lab-tildelinger ved gendannelse eller udskiftning af hele klyngen. Nye PostgreSQL-porte kræver en post i `Catalog` i `ops/adminer/gate/Portal.cs`, et godkendt mål i `Database.Open` i `ops/adminer/gate/Database.cs`, TLS, en afgrænset tjenesterolle og en adgangsregel i PostgreSQL.

### Projekter

[Projekter](https://db.mercantec.tech/?view=projects) er startsiden for administratorer og brugere med projekter. I oversigten kan du søge efter projekt, team, database, domæne eller GitHub-repo. Åbn et projekt for at se de tilknyttede databaser, projektlinks og teamrettigheder. Fra databasevisningen og fra et team kan du gå tilbage til projektet.

En administrator i Mercantec Auth kan vælge **Nyt projekt** eller **Rediger projekt**. Vælg et navn og eventuelt en beskrivelse. Tilknyt teams og databaser. Et team eller en database kan indgå i flere projekter. Vælg **Ingen adgang**, **Kun læsning** eller **Redigering** for hvert team på hver database. Nye kombinationer starter med læsning. Gennemgå ændringerne og bekræft, før de træder i kraft.

Under **Projektlinks** kan du tilføje flere adresser til en frontend, et API eller et GitHub-repo. Indsæt en HTTP- eller HTTPS-adresse med valgfri sti, eller skriv `ejer/repo` for GitHub. Undlad adgangskoder, API-nøgler og tokens. Gem projektet for at offentliggøre ændringerne. Linkene ændrer ingen forbindelser eller rettigheder på eksterne tjenester.

Åbn projektet som administrator, og vælg **Nyt team**. Angiv navn, vælg eventuelt medlemmer fra Mercantec Auth og indstil rettighederne for hver database. Teamet oprettes og knyttes til projektet i samme handling.

Vælg **Inviter bruger** og søg i Mercantec Auth. Med **Kun dette projekt** kan du vælge adgang pr. database og senere ændre eller fjerne den under **Personlig adgang**. Vælger du et team, bliver brugeren medlem på tværs af alle teamets projekter. Begge valg træder i kraft ved bekræftelse i Data Studio. Der sendes ingen e-mail.

Personligt inviterede, medlemmer af projektets teams og personer med adgang til mindst én tilknyttet database kan se projektets beskrivelse og alle links. Vælg **Ingen adgang** på alle databaser for kun at dele projekt og links. Delte databaser kan gøre andre projekters links synlige. I projektet ser brugere kun egne teams og de databaser, de har adgang til. Når en database kobles fra, fjernes også personlige tildelinger til den gennem projektet. Ved sletning fjernes projektet, dets links og projektadgang. Databaser, teams og uafhængige tildelinger bevares.

Ved opgraderingen migreres links i `state/access.db` i én transaktion. DEV og PROD samles under Mercanlink, når der findes gamle links til mindst én af dem. Det eksisterende Mercanlink-teams direkte DEV- og PROD-tildelinger flyttes til projektet uden at ændre niveauerne. Demo og hver Lab-booking med links får et separat projekt. De oprindelige links bevares i `legacy_project_links`. Gennemgå Lab-koblinger ved udskiftning af klyngen, da de følger databasens OID. Ved tilbagerulning skal portalens database og kode passe sammen.

### Teams

Alle, der er logget ind, kan finde [Teams](https://db.mercantec.tech/?view=teams). Som bruger ser du teamnavne og din egen status. Vælg **Ansøg**, skriv eventuelt en besked, og send den. Du kan trække en afventende ansøgning tilbage, opdatere status og søge igen efter et afslag. Ansøgningen giver i sig selv ingen adgang.

Administratorer behandler ansøgninger under [Teams → Ansøgninger](https://db.mercantec.tech/admin?view=teams). Gennemgå teamets projekter og databaseadgang før godkendelse. Hvis teamet eller dets projekter er ændret, skal du gennemgå de nye oplysninger. En administrator kan ikke godkende sin egen ansøgning. Når en bruger bliver medlem, fjernes ansøgningen automatisk, også hvis brugeren blev inviteret direkte til teamet.

Fra teamoversigten kan administratorer også oprette et team uden projekt og vælge medlemmer fra Mercantec Auth. Brug **Direkte databaseadgang** til tildelinger, som skal gælde uafhængigt af et projekt.

Det højeste niveau fra personlige invitationer, projekter og direkte teamtildelinger gælder pr. database. Hvis et hold kun læser PROD, kan en bruger med en personlig redigeringstilladelse stadig skrive. Når tilladelsen fjernes, har brugeren stadig holdets læseadgang. For at fjerne al adgang skal du gennemgå både de personlige tildelinger og teammedlemskaberne. En administrator beholder sin grundadgang. Et medlemskab, som en administrator har givet sig selv, kræver fortsat Admin-rollen.

Medlemskab kontrolleres på hver databaseforespørgsel. Når et team slettes eller et medlem fjernes, forsvinder kun teamets bidrag til adgangen. Brugere ser de teams, der giver dem adgang, i databaseoversigten. Kun administratorer kan se hele medlemslisten. Teamrettigheder gælder også for login fra **Tilslut lokalt**.

Teamnavne, Auth-id'er, database-id'er og adgangsniveauer samt ændringshistorik ligger i den samme SQLite-fil som invitationerne. Tag en konsistent kopi af `state/access.db` før opdatering. Administratorer, der redigerer samme team samtidigt, skal hente den nyeste version efter en konflikt. Hvis Lab-kataloget er utilgængeligt, kan en eksisterende tildeling bevares eller fjernes. Gennemgå teamtildelinger ved gendannelse af Lab-klyngen.

### Dagligt arbejde

Vælg **Tilslut** i listen eller **Tilslut lokalt** inde i databasen. Dit personlige login hentes automatisk med den adgang, du har via Mercantec Auth, teams og invitationer. Vælg Npgsql, .NET User Secrets, PostgreSQL-URI, .env, psql, Python, Node.js, JDBC eller felter til DBeaver og pgAdmin. **Kopiér med kode** medtager adgangskoden, selvom den er skjult på skærmen. Opbevar den lokalt uden for Git. **Hent skabelon** udelader koden. Ved brug af psql kopieres koden separat til terminalens kodeprompt, så den holdes ude af kommandohistorikken.

Samme personlige kode gælder i op til 24 timer fra første hentning. Efter udløb eller ændret adgangsniveau åbner du dialogen igen og opdaterer din lokale konfiguration. Demo kræver fortsat en tilladt IP-adresse. Lab giver et separat login til den valgte booking og udleverer ikke ejerens kode til delte brugere.

DEV, PROD og Demo bruger som standard krypteret TLS uden lokal CA-fil. Npgsql, JDBC og libpq bruger `require` med krav om channel binding. Node-eksemplet aktiverer forhandling af channel binding. Vælg **Avanceret TLS** og **verify-full** med det tilhørende CA-certifikat for også at kontrollere certifikatkæde og værtsnavn. Lab bruger systemets CA-lager som standard. Brug alternativet **require** hvis din klient mangler understøttelse af systemlageret. Se [PostgreSQLs forbindelsesparametre](https://www.postgresql.org/docs/17/libpq-connect.html), [Npgsql og TLS](https://www.npgsql.org/doc/security.html) og [JDBC og TLS](https://jdbc.postgresql.org/documentation/ssl/).

Kør `node --test formats.test.js` i `ops/adminer/gate/ui` for at teste formater, specialtegn, adresser og certifikatvalg.

- Vælg et skema eller en tabel i træet. **Data** viser rækker med søgning, filter, sortering og sidevalg. Klik på en værdi for at se hele indholdet. Med redigering kan du indsætte eller kopiere rækker. Ændring og sletning i tabelvisningen kræver en primærnøgle og en uændret rækkeversion.
- **Struktur** viser kolonner, nøgler, indeks, triggere og definitioner. I DEV kan du oprette objekter og redigere tabelstrukturen. Læs altid bekræftelsen ved sletning.
- I **SQL-editor** kører Ctrl+Enter eller Cmd+Enter markeringen eller hele fanen. **Plan** viser EXPLAIN. Åbn en SQL-fil i en ny fane med uploadknappen. Kladder og de seneste 20 forespørgsler gemmes pr. bruger og database i fanens session. Undgå hemmeligheder i forespørgsler. En webforespørgsel bruger en ny PostgreSQL-forbindelse og sin egen transaktion. Webklienten accepterer almindelig SQL og afgrænset DDL. Roller, serveradministration, installation af udvidelser og procedurekode er ikke en del af editoren.
- SQL-input er begrænset til 2 MiB og 5.000 sætninger. SQL-resultater viser op til 1.000 rækker og højst 4 MiB rå data. En kommando har 18 sekunder og en samlet editorforespørgsel 30 sekunder. Brug mindre forespørgsler ved timeout.
- **Eksportér** henter tabeller fra det valgte skema eller en enkelt tabel i SQL, CSV eller JSON. SQL kan indeholde tabelstruktur, data eller begge dele. Funktioner, brugerdefinerede typer og roller skal sikres separat ved flytning. Brug fortsat PostgreSQL-backup til gendannelse. Valider CSV med kolonnenavne i DEV før import.
- Forespørgsler kører med den valgte databases tjenesterolle. PostgreSQL kan vise samtidige forespørgsler for samme rolle i sine systemvisninger. Lab har en fælles læserolle. Brug separate roller ved krav om isolation af forespørgselstekst, og kontrollér funktioner med forhøjede rettigheder.

### Drift af portalen

Dokploy kører `docker-compose.adminer.yml` separat. Cloudflare fører db.mercantec.tech til Traefik på port 80. Traefik sender kun den registrerede vært til webtjenesten på port 8080. Den gamle tunnel til 127.0.0.1:9304 viderestiller browseren fra `ML_LEGACY_HOST` til den nye forside uden parametre. .NET-tjenesten validerer Mercantec Auth, kontrollerer rettigheder ved hver databaseoperation og forbinder direkte via Npgsql. Brugerne logger ind igen efter genstart. Tildelingerne bevares.

- Sæt `AUTH_ISSUER`, `AUTH_AUDIENCE`, `AUTH_CLIENT_ID` og `ML_ADMIN_HOST` i Dokploy. Registrér portalens HTTPS-origin og den eksakte callback `https://db.mercantec.tech/auth/callback` i Mercantec Auth. Brugeropslag foretages med den aktive administrators adgangstoken.
- Angiv `ML_DATABASE_HOST`, `ML_DEV_NETWORK`, `ML_PROD_NETWORK`, `ML_CA_FILE` og `ML_LAB_IP`. `ML_ADMIN_DEV_IP` og `ML_ADMIN_PROD_IP` skal matche databaseprojektets værdier. Portalen bruger private netværksadresser og verificerer PostgreSQL-certifikater. BigMachine skal tillade portalværtens private IP for de specifikke roller.
- Kør `ops/adminer/roles.sql` én gang som lokal DBA pr. instans. Sæt alle fire psql-variable `dev`, `prod`, `demo` og `lab` til false undtagen den valgte instans, som sættes til true. Vælg `appdb` for DEV og PROD, `pg_demo` for Demo og `postgres` for Lab. Opret først de almindelige applikationsroller for Mercanlink og bookingtabellerne for Lab. Brug `\password` til at sætte særskilte tilfældige koder.
- Kør derefter `ops/adminer/levels.sql` én gang med samme variable og databaser. Brug særskilte login til `ml_web_dev_read`, `ml_web_prod_edit`, `ml_web_demo_edit` og `ml_web_lab_edit`. Montér de fire ekstra kodefiler under `studio/` med navnene `dev_read.password`, `prod_edit.password`, `demo_edit.password` og `lab_edit.password`. Klargør adgangsreglerne i `ops/postgres/start.sh` og i mainhost-status for Demo og Lab. Genstart Lab-portalen efter rolleoprettelsen, så både nuværende og kommende bookinger tildeler rettigheder. Kontrollér hver forbindelse før åbning.
- Ved første opstart migreres adgangsloggen i en SQLite-transaktion. Eksisterende DEV-tildelinger beholder redigering. Øvrige tildelinger beholder læseadgang. Tag backup af `state/access.db` før opdatering. En ældre portal vil tolke alle DEV-tildelinger som fuld adgang. Spær derfor adgangen før en eventuel tilbagerulning og gennemgå tildelingerne. Test med `dotnet run --project ops/adminer/gate-tests --configuration Release`.
- Under `ML_PORTAL_DIR` monteres `studio/{dev,prod,demo,lab}.password` for de tilsvarende `ml_web_*`-roller og `demo-ca.crt` til webtjenesten. Samme tjeneste skal have `catalog.password` til `ml_web_catalog` og skriveadgang til `state`. Begræns filadgang til de respektive containerbrugere og hold hemmeligheder uden for Git.
- `state/access.db` er en separat SQLite-database med Auth-id for administrator og modtager, database-id, handling og tidspunkt. Tag en konsistent, beskyttet kopi med SQLite backup, og gennemgå tildelinger efter gendannelse. PostgreSQL-arkivet omfatter ikke denne fil.

## Direkte PostgreSQL-forbindelser

### Automatisk udstedelse

Kør `psql -X -U postgres -d postgres -v cluster=dev -f ops/adminer/personal.sql` som lokal DBA efter installation af portalens roller. Vælg det rigtige miljø med `cluster` på hver instans (dev, prod, demo, lab). Giv `ml_studio_issuer` sin egen tilfældige SCRAM-kode pr. instans med `\password`, og aktivér rollen med `ALTER ROLE ml_studio_issuer LOGIN`. Den må kun forbinde til vedligeholdelsesdatabasen fra portalens interne adresse. Adgangsreglerne ligger i `ops/postgres/start.sh` og i mainhost-status i `lab/pg_hba.conf` og `demos/postgres/pg_hba.demo.conf`. Kontrollér `pg_hba_file_rules` før genindlæsning. Lad aldrig webtjenesten bruge en superbruger eller en rolle med CREATEROLE.

Under `ML_PORTAL_DIR/studio` placeres `{cluster}_issuer.password` og en separat `personal.key` fra `openssl rand -base64 32`. Begræns filerne til containerens bruger. Beskyt og sikkerhedskopiér nøglen separat fra adgangsdatabasen. Portalen kører i én replika og gemmer kun metadata og tilfældige værdier til nøgleafledning i SQLite. PostgreSQL modtager kun SCRAM-verifikatorer. Login til forskellige databaser og rettighedsniveauer er adskilt. I DEV starter redigering i rollen ml_owner, så nye tabeller får projektets standardrettigheder.

Portalen fornyer PostgreSQL-adgangen hvert andet minut i perioder på højst fem minutter og kontrollerer rettigheder fra projekter, teams og invitationer. Ved fjernelse, lavere adgang eller udløb spærres det gamle login, og aktive sessioner søges afsluttet. Hvis portalen er nede, udløber adgangen til nye forbindelser efter højst fem minutter. En eksisterende session kan fortsætte, indtil spærringen gennemføres. Tab af Admin-rollen registreres ved næste portalbesøg med den ændrede rolle. Ekstern deaktivering alene i Auth kan lade et allerede udstedt login gælde frem til udløbet. Ved akut spærring skal en DBA også kalde `studio.disable` i den relevante instans og fjerne tildelingen. Kontrollér altid tildelinger og aktive login efter gendannelse af en backup.

### Manuelt oprettede udviklerlogin

Login fra `provision.sh` styres fortsat separat fra Data Studio.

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

1. Kontrollér alle datakilder og aktive forbindelser. Eksportér hver kilde med pg_dump -Fc med kompatibel version, direkte forbindelse og TLS. Opbevar eksporterne krypteret og brug kun beskyttet midlertidigt lager under import.
2. Kør bash ops/rehearse.sh source.dump target.dump. Scriptet sammenligner rækker og sekvenser fra to midlertidige gendannelser. Sammenlign også schema-only eksport, udvidelser og migrationshistorik. Afklar uoverensstemmelser før fortsættelse. Ingen automatisk overskrivning.
3. Afprøv import og rollback. Aftal driftsvindue. Stands API, integrationer, jobs og øvrige skrivninger, og gentag eksport samt afstemning. Bevar alle oprindelige volumes og kilder.
4. Sæt ML_CONTAINER til den nye PROD-container og ML_STAGE til prod. Kør bash ops/import.sh godkendt.dump import-prod. Scriptet kræver en tom instans uden andre aktive loginroller. Kontrollér resultatet mod kilden. Tag en ny fuld backup.
5. Ved behov for migrationer køres vedligeholdelsesjobbet som beskrevet under Produktion på Dokploy.
6. Eksportér det validerede PROD med pg_dump -Fc. Gentag importen med ML_STAGE=dev, korrekt ML_CONTAINER og import-dev. Kontrollér indhold og uafhængighed. Kør aldrig en løbende synkronisering.
7. Aktivér ml_api, start backend med docker-compose.yml, og kontrollér API, logins, database og Discord før driften åbnes. Undgå parallelle gamle og nye baggrundsjobs. Hvis den gamle db-container stadig kører, skal den holdes isoleret fra nye skrivninger.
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
