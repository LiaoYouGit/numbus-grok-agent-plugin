# 构建插件并把产物放到仓库根目录
# Nimbus 从 Git 安装插件时会整包复制仓库，入口程序集必须位于根目录
$ErrorActionPreference = 'Stop'

dotnet build "$PSScriptRoot/plugin/Nimbus.Plugin.GrokBuild.csproj" -c Release

$out = "$PSScriptRoot/plugin/bin/Release/net9.0"
Copy-Item "$out/Nimbus.Plugin.GrokBuild.dll" $PSScriptRoot -Force
Copy-Item "$out/Nimbus.Plugin.GrokBuild.deps.json" $PSScriptRoot -Force

Write-Host "已生成：Nimbus.Plugin.GrokBuild.dll / .deps.json"
