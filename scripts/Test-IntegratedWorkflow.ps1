param(
    [string] $Gateway = 'http://127.0.0.1:8080',
    [string] $DemoInbox = 'http://127.0.0.1:5105',
    [string] $Integrator = 'http://127.0.0.1:8290',
    [string] $Configuration = '.env',
    [string] $Mobile = '+94700000001'
)
$ErrorActionPreference = 'Stop'
$settings = @{}
foreach ($line in Get-Content -LiteralPath $Configuration) {
    if ($line -match '^([A-Z][A-Z0-9_]*)=(.*)$') { $settings[$Matches[1]] = $Matches[2] }
}
function Send([string] $Method, [string] $Path, $Body = $null, [hashtable] $Headers = @{}) {
    $request = @{ Method = $Method; Uri = "$Gateway/api/v1$Path"; Headers = $Headers; TimeoutSec = 15 }
    if ($null -ne $Body) { $request.ContentType = 'application/json'; $request.Body = ConvertTo-Json $Body -Compress }
    try { Invoke-RestMethod @request }
    catch {
        throw "$Method $Path failed. $($_.Exception.Message) $($_.ErrorDetails.Message)"
    }
}
function Until([scriptblock] $Check, [string] $Name) {
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        $result = & $Check
        if ($result) { return $result }
        Start-Sleep -Seconds 2
    }
    throw "Timed out waiting for $Name."
}
function Assert-Status([string] $Method, [string] $Path, [int] $Expected, [hashtable] $Headers = @{}) {
    $response = Invoke-WebRequest -UseBasicParsing -Method $Method -Uri "$Gateway$Path" `
        -Headers $Headers -TimeoutSec 15 -SkipHttpErrorCheck
    if ($response.StatusCode -ne $Expected) {
        throw "$Method $Path returned $($response.StatusCode), expected $Expected."
    }
}
function Take-Otp([string] $id) {
    try {
        Invoke-RestMethod -Method Post -Uri "$DemoInbox/internal/v1/development/inbox/$id/take" `
            -Headers @{ 'X-Internal-Key' = $settings['NOTIFICATION_INTERNAL_KEY'] } -TimeoutSec 5
    } catch {
        if ($_.Exception.Response.StatusCode -ne [System.Net.HttpStatusCode]::NotFound) { throw }
    }
}
$null = Until {
    try { (Invoke-WebRequest -UseBasicParsing -Uri "$Gateway/health/ready" -TimeoutSec 5).StatusCode -eq 200 } catch { $false }
} 'gateway readiness'
Assert-Status 'Get' '/api/v1/bills' 401
Assert-Status 'Post' '/api/v1/payments/webhooks/mock-gateway' 404
Assert-Status 'Get' '/internal/v1/development/outbox' 404
$challenge = Send 'Post' '/auth/register/request-otp' @{ mobileNumber = $Mobile }
$delivery = Until { Take-Otp $challenge.challengeId } 'broker-driven OTP delivery'
$ticket = Send 'Post' '/auth/register/verify-otp' @{ challengeId = $challenge.challengeId; code = $delivery.secret }
$password = 'Demo!' + [Guid]::NewGuid().ToString('N') + 'a1'
$null = Send 'Post' '/auth/register/complete' @{ registrationToken = $ticket.registrationToken; password = $password }
$tokens = Send 'Post' '/auth/login' @{ userName = $Mobile; password = $password }
$customer = @{ Authorization = "Bearer $($tokens.accessToken)" }
Assert-Status 'Post' '/api/v1/admin/bills/generate' 403 $customer
$dashboard = Send 'Get' '/dashboard' $null $customer
if (!$dashboard.profile.id -or !$dashboard.subscribers.items) { throw 'Incomplete WSO2 dashboard.' }
$admin = Send 'Post' '/auth/login' @{ userName = 'demo.admin'; password = $settings['DEMO_ADMIN_PASSWORD'] }
$administrator = @{ Authorization = "Bearer $($admin.accessToken)" }
$account = $dashboard.subscribers.items | Where-Object mobileNumber -EQ $Mobile | Select-Object -First 1
$product = (Send 'Get' '/catalog/services').items | Where-Object name -EQ 'Everyday 20 GB' | Select-Object -First 1
$operation = Send 'Post' '/subscriptions/activate' @{ subscriberId = $account.subscriberId; serviceProductId = $product.id } $customer
if ($operation.status -ne 'Succeeded') { throw 'Provisioning did not succeed.' }
$alternate = $dashboard.subscribers.items | Where-Object subscriberId -NE $account.subscriberId | Select-Object -First 1
$billingAccount = if ($alternate) { $alternate } else { $account }
$bill = Send 'Post' '/admin/bills/generate' @{
    customerId = $dashboard.profile.id; subscriberId = $billingAccount.subscriberId; month = [DateTime]::UtcNow.ToString('yyyy-MM-01')
} $administrator
$headers = $customer.Clone()
$headers['Idempotency-Key'] = [Guid]::NewGuid().ToString('N')
$payment = Send 'Post' '/payments' @{ billId = $bill.id } $headers
$null = Invoke-WebRequest -UseBasicParsing -Uri $payment.checkoutUrl -TimeoutSec 15
$null = Invoke-WebRequest -UseBasicParsing -Uri $payment.checkoutUrl -Method Post -Body @{ outcome = 'Succeeded' } -TimeoutSec 15
$null = Until {
    (Send 'Get' "/bills/$($bill.id)" $null $customer).status -eq 'Paid'
} 'automatic billing settlement'
$null = Until {
    $types = (Send 'Get' '/notifications?limit=100' $null $customer).items.type
    'SubscriptionActivated' -in $types -and 'PaymentCompleted' -in $types -and 'BillPaymentApplied' -in $types
} 'asynchronous notifications'
$issue = @{
    customerId = $dashboard.profile.id
    eventId = [Guid]::NewGuid().ToString('D')
    reference = 'Simulated service issue'
}
$null = Invoke-RestMethod -Method Post -Uri "$Integrator/integration/alerts/service-issue" `
    -Headers @{ 'X-Internal-Key' = $settings['ALERT_INTERNAL_KEY'] } -TimeoutSec 15 `
    -ContentType 'application/json' -Body (ConvertTo-Json $issue -Compress)
$null = Until {
    'ServiceIssueReported' -in (Send 'Get' '/notifications?limit=100' $null $customer).items.type
} 'WSO2 service issue notification'
Write-Output 'Registration, gateway access rules, WSO2 dashboard, provisioning, checkout, billing settlement, and RabbitMQ notifications verified.'
