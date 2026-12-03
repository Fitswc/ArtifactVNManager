# 游戏信息来源

「智能混合源」默认排在首位，VNDB、Bangumi 和月幕 Gal 仍可独立选择。混合源只合并名称能唯一对应的条目。
月幕 Gal 提供中文名、简介、角色和声优。VNDB 提供原名、封面、图集、厂商、发售日期、标签和预计时长，Bangumi 提供备用封面。
标签合并 VNDB 的非剧透标签、Bangumi 的社区与分类标签、月幕 Gal 的游戏类型以及启用的自定义来源标签。
详情页默认折叠标签，展开时优先显示中文。自定义来源的 `fields.tags` 指向字符串数组，默认读取 `tags`。
VNDB 和 Bangumi 的有效评分折算到十分制后取平均，只有一家有分时直接采用该分，两家均缺失时可采用月幕 Gal 的有效评分。
入库按标题、原名和译名检查重复，比较时忽略大小写和多余空白，并统一全角、半角字符。
月幕游戏资料来自[月幕 Galgame 开放 API](https://www.ymgal.games/developer)，使用公开客户端凭证。

选中刮削条目后可放大预览，入库时保存该条目的封面。预览用缩略图，入库优先保存原图（原图不可用时回退到缩略图）。游戏库卡片和详情页共用已保存的封面。已入库的游戏可用“搜索游戏信息”
重新应用来源条目来更新封面。图集和背景图片由 VNDB 提供。

在“设置”中选择“打开来源配置”编辑 `config/scrapers.json`。应用在打开来源选择窗口时重新读取配置。数值越小的
`priority` 越靠前，列表首项是默认搜索来源。月幕Gal 的来源 ID 为 `ymgal`，默认优先级为 `20`。

```json
{
  "sources": [
    { "id": "vndb", "enabled": true, "priority": 10 },
    { "id": "bangumi", "enabled": true, "priority": 0 },
    { "id": "ymgal", "enabled": true, "priority": 20 },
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
