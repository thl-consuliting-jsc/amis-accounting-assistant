function Add-HookRoute($config,$backup){
    $xml=New-Object System.Xml.XmlDocument
    $xml.PreserveWhitespace=$true
    $xml.Load($config)
    $rules=$xml.SelectSingleNode('/configuration/system.webServer/rewrite/rules')
    if(!$rules){throw 'Client web.config requires IIS Rewrite rules'}
    $rule=$xml.CreateElement('rule')
    $rule.SetAttribute('name','THL GitHub webhook')
    $rule.SetAttribute('stopProcessing','true')
    $rule.InnerXml='<match url="^thl-deploy/github/?$"/><conditions><add input="{HTTPS}" pattern="^ON$"/></conditions><action type="Rewrite" url="http://127.0.0.1:19095/github" appendQueryString="false"/>'
    $old=$rules.SelectSingleNode('rule[@name="THL GitHub webhook"]')
    if($old -and $old.OuterXml -eq $rule.OuterXml -and $rules.SelectSingleNode('rule') -eq $old){return}
    if($old){$null=$rules.RemoveChild($old)}
    $null=$rules.PrependChild($rule)
    # Stage alongside web.config so inherited IIS read permissions survive replacement.
    $temp=Join-Path (Split-Path -Parent $config) ("thl-"+[guid]::NewGuid().ToString('N')+".config")
    $xml.Save($temp)
    [IO.File]::Replace($temp,$config,$backup)
}
