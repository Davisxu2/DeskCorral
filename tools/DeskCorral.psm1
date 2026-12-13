<#
.SYNOPSIS
    DeskCorral 轻量 PowerShell 客户端模块。

.DESCRIPTION
    直连运行中 DeskCorral 的当前用户 Named Pipe（DeskCorral_SingleInstance_IPC），
    以 UTF-8 无 BOM、按行 JSON 收发 IpcCommandRequest / IpcCommandResponse。
    字段名与 src/DeskCorral/Services/IpcProtocol.cs 的 camelCase 源生成序列化保持一致：
      请求：op / fence / id / text / dueDate / isPinned / completed / overdueOnly
      响应：ok / message / error / fences / todos / affectedCount / offlineMode
    本模块只走管道，不做离线回退；DeskCorral 未运行时请改用 DeskCorral.exe todo ...（会离线读写 config.json）。

.EXAMPLE
    Import-Module .\tools\DeskCorral.psm1
    Add-DeskCorralTodo -Text "整理周报" -Due tomorrow -Pin
    Get-DeskCorralTodo -Overdue | Complete-DeskCorralTodo
#>

Set-StrictMode -Version 2.0

$script:PipeName = 'DeskCorral_SingleInstance_IPC'
$script:ConnectTimeoutMs = 1500
$script:ResponseTimeoutMs = 10000

function Invoke-DeskCorralIpc {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [System.Collections.IDictionary]$Request
    )

    $payload = ConvertTo-Json -InputObject $Request -Compress -Depth 5
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    $client = New-Object System.IO.Pipes.NamedPipeClientStream('.', $script:PipeName, [System.IO.Pipes.PipeDirection]::InOut)
    try {
        try {
            $client.Connect($script:ConnectTimeoutMs)
        }
        catch {
            throw "无法连接 DeskCorral（管道 $($script:PipeName) 连接超时或不存在）。请先启动 DeskCorral 后重试；若需在未运行时离线修改，请使用 DeskCorral.exe todo ... 命令。"
        }

        $writer = New-Object System.IO.StreamWriter($client, $utf8NoBom, 4096, $true)
        $writer.NewLine = "`n"
        $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($client, $utf8NoBom, $true, 4096, $true)
        try {
            $writer.WriteLine($payload)

            $readTask = $reader.ReadLineAsync()
            if (-not $readTask.Wait($script:ResponseTimeoutMs)) {
                throw "已发送给 DeskCorral，但 $([int]($script:ResponseTimeoutMs / 1000)) 秒内未收到应答；请用 Get-DeskCorralTodo 确认结果后再决定是否重试。"
            }
            $line = $readTask.Result
        }
        finally {
            $reader.Dispose()
            $writer.Dispose()
        }
    }
    finally {
        $client.Dispose()
    }

    if ([string]::IsNullOrWhiteSpace($line)) {
        throw "DeskCorral 未返回任何应答（可能正在退出）；请确认 DeskCorral 正常运行后重试。"
    }
    return $line
}

function Resolve-DeskCorralResponse {
    param(
        [Parameter(Mandatory = $true)][string]$Line,
        [switch]$Json,
        [string]$Property
    )

    if ($Json) {
        return $Line
    }

    $resp = $Line | ConvertFrom-Json
    if (-not $resp.ok) {
        $err = if ($resp.PSObject.Properties['error'] -and $resp.error) { $resp.error } else { '未知错误' }
        throw "DeskCorral 返回失败：$err"
    }

    if ($Property) {
        if ($resp.PSObject.Properties[$Property] -and $null -ne $resp.$Property) {
            # 逐项输出，便于管道衔接（如 Get-DeskCorralTodo | Complete-DeskCorralTodo）
            foreach ($item in @($resp.$Property)) { $item }
        }
        return
    }

    return $resp
}

function New-DeskCorralRequest {
    param([Parameter(Mandatory = $true)][string]$Op)
    $req = [ordered]@{}
    $req['op'] = $Op
    return $req
}

function Get-DeskCorralFence {
    <#
    .SYNOPSIS 列出所有备忘录围栏及其待办统计（op = fence.list）。
    #>
    [CmdletBinding()]
    param([switch]$Json)

    $req = New-DeskCorralRequest -Op 'fence.list'
    $line = Invoke-DeskCorralIpc -Request $req
    Resolve-DeskCorralResponse -Line $line -Json:$Json -Property 'fences'
}

function Get-DeskCorralTodo {
    <#
    .SYNOPSIS 列出待办（op = todo.list）。-Fence 按围栏标题或 ID 过滤，-Overdue 仅列出已逾期。
    #>
    [CmdletBinding()]
    param(
        [string]$Fence,
        [switch]$Overdue,
        [switch]$Json
    )

    $req = New-DeskCorralRequest -Op 'todo.list'
    if ($Fence) { $req['fence'] = $Fence }
    if ($Overdue) { $req['overdueOnly'] = $true }
    $line = Invoke-DeskCorralIpc -Request $req
    Resolve-DeskCorralResponse -Line $line -Json:$Json -Property 'todos'
}

function Add-DeskCorralTodo {
    <#
    .SYNOPSIS 新增待办（op = todo.add）。-Due 支持 yyyy-MM-dd / today / tomorrow。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true, Position = 0)]
        [string]$Text,
        [string]$Fence,
        [string]$Due,
        [switch]$Pin,
        [switch]$Json
    )

    $req = New-DeskCorralRequest -Op 'todo.add'
    $req['text'] = $Text
    if ($Fence) { $req['fence'] = $Fence }
    if ($Due) { $req['dueDate'] = $Due }
    if ($PSBoundParameters.ContainsKey('Pin')) { $req['isPinned'] = [bool]$Pin }
    $line = Invoke-DeskCorralIpc -Request $req
    Resolve-DeskCorralResponse -Line $line -Json:$Json
}

function Update-DeskCorralTodo {
    <#
    .SYNOPSIS 修改待办（op = todo.update）。-Due clear 清除截止日期；-Pin:$false 取消置顶。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipelineByPropertyName = $true)]
        [string]$Id,
        [string]$Fence,
        [string]$Text,
        [string]$Due,
        [switch]$Pin,
        [switch]$Json
    )

    process {
        $req = New-DeskCorralRequest -Op 'todo.update'
        $req['id'] = $Id
        if ($Fence) { $req['fence'] = $Fence }
        if ($PSBoundParameters.ContainsKey('Text')) { $req['text'] = $Text }
        if ($Due) { $req['dueDate'] = $Due }
        if ($PSBoundParameters.ContainsKey('Pin')) { $req['isPinned'] = [bool]$Pin }
        $line = Invoke-DeskCorralIpc -Request $req
        Resolve-DeskCorralResponse -Line $line -Json:$Json
    }
}

function Complete-DeskCorralTodo {
    <#
    .SYNOPSIS 标记待办完成；加 -Undo 恢复为未完成（op = todo.complete，completed = true/false）。
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipelineByPropertyName = $true)]
        [string]$Id,
        [string]$Fence,
        [switch]$Undo,
        [switch]$Json
    )

    process {
        # 主程序 TodoCommandService 只识别 todo.complete，完成/撤销由 completed 字段区分
        $req = New-DeskCorralRequest -Op 'todo.complete'
        $req['id'] = $Id
        if ($Fence) { $req['fence'] = $Fence }
        $req['completed'] = (-not $Undo)
        $line = Invoke-DeskCorralIpc -Request $req
        Resolve-DeskCorralResponse -Line $line -Json:$Json
    }
}

function Remove-DeskCorralTodo {
    <#
    .SYNOPSIS 删除待办（op = todo.delete）。仅删除备忘录中的待办条目，不涉及任何磁盘文件。
    #>
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [Parameter(Mandatory = $true, Position = 0, ValueFromPipelineByPropertyName = $true)]
        [string]$Id,
        [string]$Fence,
        [switch]$Json
    )

    process {
        if (-not $PSCmdlet.ShouldProcess($Id, '删除 DeskCorral 待办')) { return }
        $req = New-DeskCorralRequest -Op 'todo.delete'
        $req['id'] = $Id
        if ($Fence) { $req['fence'] = $Fence }
        $line = Invoke-DeskCorralIpc -Request $req
        Resolve-DeskCorralResponse -Line $line -Json:$Json
    }
}

Export-ModuleMember -Function @(
    'Get-DeskCorralFence',
    'Get-DeskCorralTodo',
    'Add-DeskCorralTodo',
    'Update-DeskCorralTodo',
    'Complete-DeskCorralTodo',
    'Remove-DeskCorralTodo'
)
