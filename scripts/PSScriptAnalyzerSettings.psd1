@{
    Severity = @('Error', 'Warning')

    ExcludeRules = @(
        # Interactive developer and CI scripts intentionally use Write-Host for colored step summaries
        'PSAvoidUsingWriteHost'
    )

    Rules = @{
        PSUseCompatibleSyntax = @{
            Enable         = $true
            TargetVersions = @(
                '5.1',
                '7.0',
                '7.4'
            )
        }
        PSUseDeclaredVarsMoreThanAssignments = @{
            Enable = $true
        }
        PSAvoidUsingCmdletAliases = @{
            Enable = $true
        }
        PSAvoidUsingPositionalParameters = @{
            Enable = $false
        }
    }
}
