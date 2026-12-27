FROM alpine:3.25.1
RUN apk add --no-cache openssl
COPY issue.sh /usr/local/bin/issue
ENTRYPOINT ["issue"]
