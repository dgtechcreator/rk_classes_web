# AI Assistant (floating chat box)

Staff pages par neeche-right **AI** button. Free built-in engine (koi API key nahi). Sirf data padhta hai.

**Puchne ke example:** `is mahine ki fee collection class wise chart me`, `5000 se jyada pending kiski hai`,
`aaj kaun absent hai`, `75% se kam attendance wale`, `top 5 students`, `pichle 3 mahine ka income vs expense`,
`aaj ki poori report`; follow-up: `isko pie chart me`.

**Deploy:** (1) `SQL/85_AiAssistant.sql` chala kar jaanchein (kuch badalta nahi) (2) web publish karein
(3) admin login se `/Assistant/Health` kholein - har report `ok: true` honi chahiye.

**Band karna:** appsettings.json me `"Ai": { "Enabled": false }`.

**Code:** `SchoolMS.AI/` (engine; reports aur business rules `Semantic/SchoolCatalog.cs` me),
web me `AssistantController`, `_AiChat.cshtml`, `ai-chat.js/css`, `Utils/AssistantSetup.cs`.

**AI model (optional):** `Ai:Provider` = `Ollama` ya `OpenAI` (BaseUrl, Model; key env `AI_API_KEY`).
Model ko sirf sawaal aur report / column / class ke naam jaate hain.

**Dhyan rahe:** har sawaal samajh me aaye ye zaroori nahi - jawab ke upar ke filter chips aur peeli warning dekhein.
