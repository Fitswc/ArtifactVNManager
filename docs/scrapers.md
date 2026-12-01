# 游戏信息来源

在“设置”中选择“打开来源配置”编辑 `config/scrapers.json`。下次打开“添加游戏”时，应用会重新读取配置。VNDB 和 Bangumi
默认启用，数值越小的 `priority` 越靠前，列表首项是默认搜索来源。

```json
{
  "sources": [
    { "id": "vndb", "enabled": true, "priority": 10 },
    { "id": "bangumi", "enabled": true, "priority": 0 },
    {
      "id": "catalog",
      "name": "自选目录",
      "searchUrl": "https://catalog.example/api/games?q={query}",
      "resultsPath": "data.games",
      "fields": {
        "id": "gameId",
        "title": "names.display",
        "developer": "studio.name",
        "description": "summary",
        "coverThumbnail": "images.thumb",
        "coverOriginal": "images.full"
      }
    }
  ]
}
```

- 自定义接口接收 HTTP GET 请求。`{query}` 由 URL 编码后的游戏标题替换。
- `resultsPath` 使用点号访问对象属性。响应根节点是数组时可省略。
- 每项必须有字符串或数字 ID，以及字符串标题。`fields` 还可映射 `originalTitle`、`chineseTitle`、`developer`、`releaseDate`、
  `rating`、`description`、`coverThumbnail` 和 `coverOriginal`。未配置的字段默认从同名属性读取。日期支持年、年月或完整日期，评分为
  0–10。
- 图片可以使用相对或绝对 URL，其协议、域名和端口须与搜索接口一致。`enabled` 默认为 `true`，自定义来源的 `priority` 默认为
  `100`。

## 下载 VNDB 游玩状态

在设置中保存带 `listread` 权限的 VNDB API Token，然后右键点击关联了 VNDB 的游戏，选择“下载 VNDB 游玩状态”。应用从 VNDB
的个人列表读取该游戏的状态标签和评分，缺失的字段保留本地值。
