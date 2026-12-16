FROM postgres:17-bookworm
RUN apt-get update && apt-get install -y --no-install-recommends pgbackrest ca-certificates curl && rm -rf /var/lib/apt/lists/*
COPY --chmod=755 start.sh backup.sh provision.sh /usr/local/bin/
COPY roles.sql /opt/mercanlink/
ENTRYPOINT ["start.sh"]
