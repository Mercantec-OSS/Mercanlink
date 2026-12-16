FROM debian:bookworm-slim
RUN apt-get update && apt-get install -y --no-install-recommends openssh-server \
    && rm -rf /var/lib/apt/lists/* /etc/ssh/ssh_host_* \
    && useradd --uid 11001 --home-dir /data --shell /usr/sbin/nologin -p '*' archive \
    && mkdir -p /run/sshd /srv/data && chown archive /srv/data
COPY sshd_config /etc/ssh/sshd_config
CMD ["/usr/sbin/sshd","-D","-e"]
