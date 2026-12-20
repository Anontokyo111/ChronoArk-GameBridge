param(
    [Parameter(Mandatory=$true)][string]$GameData,
    [string]$OutDir = (Join-Path $PSScriptRoot '../dist/tooltip-audit'),
    [ValidateSet('report','check','generate')][string]$Mode = 'report'
)
# Read metadata without loading game types or invoking constructors.
$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameData 'Managed'
Add-Type -Path (Join-Path $managed 'Mono.Cecil.dll')
$path = Join-Path $managed 'Assembly-CSharp.dll'
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($path)
function Get-MethodInstructions($method) {
    if (!$method.HasBody -or $method.Body.HasExceptionHandlers -or $method.HasGenericParameters) {
        return 'unsupported-body'
    }
    foreach ($i in $method.Body.Instructions) {
        $op = $i.OpCode.Name
        if ($op -eq 'nop') {continue}
        if ($op -eq 'ldstr' -and $i.Operand -ceq '&a') {'ldstr &a'}
        elseif ($i.Operand -is [Mono.Cecil.Cil.Instruction]) {
            # Branch indices and the emitted stream must count the same instructions.
            $target = 0
            foreach ($instruction in $method.Body.Instructions) {
                if ($instruction -eq $i.Operand) {break}
                if ($instruction.OpCode.Name -ne 'nop') {$target++}
            }
            "$op $target"
        }
        elseif ($i.Operand -is [Mono.Cecil.MemberReference]) {"$op $($i.Operand.FullName)"}
        else {$op}
    }
}
try {
    # Python owns the reviewed MVID/SHA256 pairs. Keep report open for new builds.
    $moduleId = $assembly.MainModule.Mvid
    if ($Mode -ne 'report' -and $moduleId -eq [Guid]::Empty) {
        throw 'Cannot check or generate with an empty assembly MVID.'
    }
    $types = [System.Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($type in $assembly.MainModule.GetTypes()) {$types[$type.FullName]=$type}
    $rows = foreach ($type in $types.Values) {
        if ($type.IsAbstract -or $type.IsInterface) {continue}
        $chain = @()
        $node = $type
        while ($node.FullName -cnotin @('Buff','Skill_Extended') -and $node.BaseType -and
               $types.ContainsKey($node.BaseType.FullName)) {
            $chain += $node
            $node = $types[$node.BaseType.FullName]
        }
        if (!$chain.Count -or $node.FullName -cnotin @('Buff','Skill_Extended')) {continue}
        $init = $null
        $extended = $null
        $description = $null
        $callbacks = @()
        $tagMethods = @()
        foreach ($ancestor in $chain) {
            foreach ($method in $ancestor.Methods) {
                # An extension can attach tags after the definition was cloned.
                # Record references as candidates, never as guaranteed effects.
                if ($node.FullName -ceq 'Skill_Extended' -and $method.HasBody) {
                    $touchesTags = $false
                    $keys = @()
                    foreach ($instruction in $method.Body.Instructions) {
                        $field = $instruction.Operand
                        if ($field -isnot [Mono.Cecil.FieldReference]) {continue}
                        if ($field.DeclaringType.FullName -ceq 'Skill_Extended' -and
                            $field.Name -cin @('SelfBuff','TargetBuff')) {$touchesTags = $true}
                        if ($field.DeclaringType.FullName -ceq 'GameDataEditor.GDEItemKeys' -and
                            $field.Name.StartsWith('Buff_')) {$keys += $field.Name.Substring(5)}
                    }
                    if ($touchesTags) {
                        $tagMethods += [pscustomobject]@{method=$method.Name; keys=$keys}
                    }
                }
                if ($method.Name -ceq 'DescExtended' -and !$method.Parameters.Count -and !$description) {
                    $description = $method
                }
                if ($method.Name -ceq 'ExtendedDes' -and !$method.Parameters.Count -and !$extended) {
                    $extended = $method
                }
                if ($method.Name -ceq 'Init' -and !$method.IsStatic -and !$method.Parameters.Count) {
                    if (!$init) {$init = $method}
                    continue
                }
                if ($method.Name -cin @('DescInit','DescExtended','NameExtended','ExtendedDes','BuffStat','.cctor') -or
                    $method.HasOverrides) {$callbacks += $method.Name}
            }
        }
        $ctors = @($type.Methods | Where-Object Name -CEQ '.ctor')
        $ctor = @()
        if ($ctors.Count -eq 1 -and !$ctors[0].Parameters.Count) {$ctor = @(Get-MethodInstructions $ctors[0])}
        $body = @()
        if ($init) {$body = @(Get-MethodInstructions $init)}
        $extendedBody = @()
        if ($extended) {$extendedBody = @(Get-MethodInstructions $extended)}
        $descriptionBody = @()
        if ($description) {$descriptionBody = @(Get-MethodInstructions $description)}
        [pscustomobject]@{
            description=$descriptionBody; tags=$tagMethods
            extended=$extendedBody
            root=$node.FullName; name=$type.FullName; parent=$type.BaseType.FullName
            callbacks=$callbacks; ctor=$ctor; init=$body; declared=$init.DeclaringType.FullName
        }
    }
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    $metadata = Join-Path $OutDir 'metadata.json'
    [pscustomobject]@{
        sha256=(Get-FileHash $path -Algorithm SHA256).Hash
        module=$moduleId.ToString()
        types=@($rows)
    } | ConvertTo-Json -Depth 6 | Set-Content -Encoding UTF8 -LiteralPath $metadata
} finally {$assembly.Dispose()}
python (Join-Path $PSScriptRoot 'tooltip_audit.py') $metadata (Join-Path $GameData 'StreamingAssets') $Mode
if ($LASTEXITCODE) {throw "Tooltip audit failed ($LASTEXITCODE)"}
