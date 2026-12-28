Get-PnpDevice -Status OK -Class USB,HIDClass,Bluetooth,Media,AudioEndpoint |
    Where-Object {
        $_.FriendlyName -match 'HECATE|耳机|headset|Headset|Headphone|Audio|2\.4|Receiver|dongle|Dongle|G5|EM9|A98' -or
        $_.InstanceId -match 'VID_35BB|VID_260D|HECATE' -or
        ($_.FriendlyName -match 'USB' -and $_.FriendlyName -match 'Device|Receiver|Audio')
    } |
    Select-Object Class, FriendlyName, InstanceId, Status |
    Sort-Object Class, FriendlyName |
    Format-Table -AutoSize |
    Out-String -Width 240

Write-Output '=== USB composite / device with VID ==='
Get-PnpDevice -Status OK -Class USB |
    Select-Object FriendlyName, InstanceId |
    Sort-Object InstanceId |
    Format-Table -AutoSize |
    Out-String -Width 220
