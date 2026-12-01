# Registers the "HSA report collector" task for the signed-in user: collect.ps1 every minute,
# without a window. Needs %LOCALAPPDATA%\HSA-reports\owner.token (the relay's owner token).
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$vbs = Join-Path $here 'collect.vbs'
$action = New-ScheduledTaskAction -Execute 'wscript.exe' -Argument "//B //Nologo `"$vbs`""
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1) -RepetitionDuration (New-TimeSpan -Days 3650)
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 10)
Register-ScheduledTask -TaskName 'HSA report collector' -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null
Write-Host 'HSA report collector installed: reports arrive in Documents\HSA reports.'
