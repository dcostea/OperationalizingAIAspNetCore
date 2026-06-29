#requires -Version 7.6

param(
	[string]$Url = "https://localhost:49855/ask",
	[int]$Count = 10,
	[string]$Prompt = "Tell me a joke."
)

function Invoke-AskRequest {
	param(
		[int]$BurstRequestNumber,
		[string]$RequestUrl,
		[string]$RequestBody
	)

	# Pull the fake provider request number out of the response text.
	function Get-ServiceRequestNumber {
		param(
			[string]$Text
		)

		if ($Text -match 'request (?<Number>\d+)')
		{
			return [int]$Matches.Number
		}

		return $null
	}

	# Invoke-RestMethod throws for HTTP 429, so try/catch keeps the output simple.
	try
	{
		$response = Invoke-RestMethod `
			-Method Post `
			-Uri $RequestUrl `
			-SkipCertificateCheck `
			-ContentType "application/json" `
			-Body $RequestBody

		$serviceRequestNumber = Get-ServiceRequestNumber -Text $response.answer

		return [pscustomobject]@{
			BurstRequest = $BurstRequestNumber
			ServiceRequest = $serviceRequestNumber
			Status = "Success"
			Answer = $response.answer
		}
	}
	catch
	{
		$errorText = $_.ErrorDetails.Message
		$serviceRequestNumber = Get-ServiceRequestNumber -Text $errorText

		return [pscustomobject]@{
			BurstRequest = $BurstRequestNumber
			ServiceRequest = $serviceRequestNumber
			Status = "RateLimited"
			Answer = $errorText
		}
	}
}

# Build the JSON body once and reuse it for every request.
$body = @{
	prompt = $Prompt
} | ConvertTo-Json

# Start Count background jobs so the requests overlap.
$jobs = foreach ($burstRequestNumber in 1..$Count)
{
	Start-Job -ScriptBlock ${function:Invoke-AskRequest} -ArgumentList $burstRequestNumber, $Url, $body
}

# Wait for all jobs, then print a small result table.
$results = $jobs | Receive-Job -Wait -AutoRemoveJob
$results |
	Sort-Object BurstRequest |
	Format-Table `
		@{ Label = "Burst"; Expression = { $_.BurstRequest } },
		@{ Label = "Service"; Expression = { $_.ServiceRequest } },
		Status,
		Answer -AutoSize
