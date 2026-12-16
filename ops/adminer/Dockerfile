FROM adminer@sha256:dfaeaaced210ca82dfeacf8ace158c16ebd6a5e20b338db88c8c36cf9e140dcf
COPY index.php /var/www/html/index.php
CMD ["php","-d","display_errors=0","-d","session.cookie_httponly=1","-d","session.cookie_secure=1","-d","session.cookie_samesite=Lax","-S","127.0.0.1:8081","/var/www/html/index.php"]
