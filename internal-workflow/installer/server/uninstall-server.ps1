# Removes the services and firewall rules. The data folder and the backups are kept on purpose.
param([Parameter(Mandatory)] [string] $AppDir)
$ErrorActionPreference = 'Continue'
foreach ($name in 'InternalWorkflowServer', 'InternalWorkflowDatabase') {
    if (Get-Service $name -ErrorAction SilentlyContinue) {
        Stop-Service $name -Force
        & sc.exe delete $name
    }
}
Get-NetFirewallRule -Group 'Internal Workflow' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
exit 0
