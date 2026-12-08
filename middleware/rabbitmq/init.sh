#!/bin/sh
set -eu

for secret in "$BROKER_APP_PASSWORD" "$BROKER_ESB_PASSWORD"; do
    case "$secret" in
        *[!A-Za-z0-9]*|'') echo 'Use alphanumeric broker passwords.' >&2; exit 1 ;;
    esac
    [ "${#secret}" -ge 16 ] || exit 1
done

request() {
    curl --fail --silent --show-error --retry 15 --retry-all-errors --retry-delay 2 --max-time 5 \
        --user "sricare-admin:$BROKER_ADMIN_PASSWORD" --header 'Content-Type: application/json' \
        --request "$1" --data "$3" "${BROKER_HTTP_URL:-http://rabbitmq:15672}/api/$2"
}
put() { request PUT "$1" "$2"; }

put 'vhosts/sricare' '{}'
put 'users/sricare-app' "{\"password\":\"$BROKER_APP_PASSWORD\",\"tags\":\"\"}"
put 'users/sricare-esb' "{\"password\":\"$BROKER_ESB_PASSWORD\",\"tags\":\"management\"}"
put 'permissions/sricare/sricare-app' '{"configure":"^$","write":"^sricare[.](commands|events)$","read":"^sricare[.](core[.]payment-events|notification[.](authentication|registration|billing|payment|subscription|service-alerts))$"}'
put 'permissions/sricare/sricare-esb' '{"configure":"^$","write":"^sricare[.]events$","read":"^$"}'
put 'topic-permissions/sricare/sricare-esb' '{"exchange":"sricare.events","write":"^service[.]issue[.]reported$","read":"^$"}'

for exchange in sricare.commands sricare.events sricare.deadletter; do
    put "exchanges/sricare/$exchange" '{"type":"topic","durable":true,"auto_delete":false,"internal":false,"arguments":{}}'
done

queue() {
    name="$1"
    exchange="$2"
    pattern="$3"
    dead_args="$4"
    dead="$name.dead"
    put "queues/sricare/$dead" "{\"durable\":true,\"auto_delete\":false,\"arguments\":$dead_args}"
    request POST "bindings/sricare/e/sricare.deadletter/q/$dead" "{\"routing_key\":\"$dead\",\"arguments\":{}}"
    put "queues/sricare/$name" "{\"durable\":true,\"auto_delete\":false,\"arguments\":{\"x-queue-type\":\"quorum\",\"x-delivery-limit\":8,\"x-dead-letter-exchange\":\"sricare.deadletter\",\"x-dead-letter-routing-key\":\"$dead\",\"x-dead-letter-strategy\":\"at-least-once\",\"x-overflow\":\"reject-publish\"}}"
    request POST "bindings/sricare/e/$exchange/q/$name" "{\"routing_key\":\"$pattern\",\"arguments\":{}}"
}

queue sricare.core.payment-events sricare.events payment.completed '{}'
queue sricare.notification.authentication sricare.commands 'identity.#' '{"x-message-ttl":900000}'
queue sricare.notification.registration sricare.events customer.registered '{}'
queue sricare.notification.billing sricare.events 'billing.#' '{}'
queue sricare.notification.payment sricare.events 'payment.#' '{}'
queue sricare.notification.subscription sricare.events 'subscription.#' '{}'
queue sricare.notification.service-alerts sricare.events 'service.#' '{}'
