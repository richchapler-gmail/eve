param(
	[Parameter(Mandatory = $true)][string]$Csl,
	[string]$Database = "evedatabase"
)

$ErrorActionPreference = "Stop"

$queryUri = "https://evedataexplorer.westus3.kusto.windows.net"
$token = az account get-access-token --resource $queryUri --query accessToken -o tsv

$headers = @{ Authorization = "Bearer $token"; "Content-Type" = "application/json" }
$body = @{ db = $Database; csl = $Csl } | ConvertTo-Json -Depth 3

# A control command goes through a different door: anything starting with a dot goes to /v1/rest/mgmt, everything else to /v2/rest/query.
$isCommand = $Csl.TrimStart().StartsWith(".")

if ($isCommand) {
	$response = Invoke-RestMethod -Method Post -Headers $headers -Uri "$queryUri/v1/rest/mgmt" -Body $body

	# v1 answers with a plain Tables array rather than v2's frames, so the primary result is found differently.
	$table = $response.Tables[0]
	$names = @($table.Columns.ColumnName)
	Write-Output ("# " + ($names -join ' | '))

	foreach ($row in $table.Rows) {
		Write-Output (($row | ForEach-Object { "$_" }) -join ' | ')
	}

	return
}

$response = Invoke-RestMethod -Method Post -Headers $headers -Uri "$queryUri/v2/rest/query" -Body $body

# Find the primary result by its frame, never by index: the response carries setup and completion
# frames around it and their order is not promised.
$table = $response | Where-Object { $_.FrameType -eq 'DataTable' -and $_.TableKind -eq 'PrimaryResult' }

$names = @($table.Columns.ColumnName)
Write-Output ("# " + ($names -join ' | '))

foreach ($row in $table.Rows) {
	Write-Output (($row | ForEach-Object { "$_" }) -join ' | ')
}