using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

// Target chooser for a condition: a floating window (move by its title, resize from any edge, place remembered)
// with a searchable, collapsible part tree, plus the on-screen banner shown while a target is picked in the 3D view
// (the first click only marks the whole group as provisional). Hovering a row (or moving to it with ↑↓) shows that
// part emphasized in the 3D view, and the camera stays usable outside the window.
public sealed class SkillSyncObjectPicker : MonoBehaviour
{
    const float RowHeight = 36, Indent = 24, Expander = 24, SearchHeight = 36, TitleHeight = 40, ToolsHeight = 28,
        LookWidth = 52, BadgeWidth = 34, PickWidth = 140, MinWidth = 400, MinHeight = 320, DefaultWidth = 460, DefaultHeight = 640, Margin = 8;
    const string WindowKey = "SkillSync.TargetWindow";
    static readonly Color32 Ink = new Color32(23, 34, 54, 255), Muted = new Color32(88, 103, 124, 255),
        Blue = new Color32(8, 102, 232, 255), BlueSoft = new Color32(234, 242, 255, 255), Line = new Color32(205, 213, 224, 255);

    public GameObject menu, picking;
    public RectTransform panel, content;
    public UnityEngine.UI.Button template, dismiss, cancel;
    public TMP_Text instruction;
    public bool IsOpen=>menu.activeSelf;
    // Clicks into the 3D view stay with the picker while it is open (a click on a part chooses it)…
    public bool BlocksPointer(Vector2 point)=>IsOpen || CoversPoint(point);
    // …but camera orbit, pan and zoom only stop over the window itself, so a part can be looked at from another side.
    public bool CoversPoint(Vector2 point)=>OverPanel(point) || (picking.activeSelf && RectTransformUtility.RectangleContainsScreenPoint((RectTransform)instruction.transform.parent,point));
    readonly List<GameObject> rows=new List<GameObject>();
    // Rows that choose a part, in list order, for ↑↓ and Enter.
    sealed class NavRow {public UnityEngine.UI.Button button;public SkillSyncRoundedGraphic background;public Color color,border;public float borderWidth;public PlacedObject candidate;public Action action;public bool tree;}
    readonly List<NavRow> navRows=new List<NavRow>();
    int keyIndex=-1, compositionFrame=-10;
    TMP_Text title, count;
    RectTransform anchor;
    float closedOnAnchorAt=-10;
    bool windowBuilt;
    static Rect? savedWindow;
    ObjectCandidatePreview preview, provisionalPreview;
    public Action CancelPicking, ConfirmPicking;
    public PlacedObject Provisional { get; private set; }
    TMP_InputField search;
    // Tree state of the open menu.
    PlacedObject[] all=new PlacedObject[0];
    readonly Dictionary<PlacedObject,List<PlacedObject>> children=new Dictionary<PlacedObject,List<PlacedObject>>();
    readonly List<PlacedObject> roots=new List<PlacedObject>();
    readonly HashSet<PlacedObject> expanded=new HashSet<PlacedObject>(), forcedClosed=new HashSet<PlacedObject>();
    readonly Dictionary<PlacedObject,string> labels=new Dictionary<PlacedObject,string>();
    Action<string> choose;
    Action eyedropper;
    string currentId, excludedId, suggestedId;

    void Awake() {dismiss.onClick.AddListener(Close);cancel.onClick.AddListener(()=>CancelPicking?.Invoke());}
    public void Close() {menu.SetActive(false);ClearPreview();keyIndex=-1;}
    // Includes the resize edges just outside the window.
    public bool OverPanel(Vector2 point)=>IsOpen && RectTransformUtility.ScreenPointToLocalPointInRectangle(panel,point,null,out var local) &&
        new Rect(panel.rect.x-8,panel.rect.y-8,panel.rect.width+16,panel.rect.height+16).Contains(local);
    void FocusSearch() {if(search && IsOpen) {search.Select();search.ActivateInputField();}}

    public static bool ConfirmPressedThisFrame()
    {
#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
#elif ENABLE_INPUT_SYSTEM
        var keyboard=Keyboard.current;
        return keyboard!=null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame);
#else
        return false;
#endif
    }

    // ---- Names shown to the user: no internal IDs, the part name first so a narrow field never cuts it. ----
    public static string PartName(PlacedObject part)
    {
        string name=part.GetDisplayName();
        if(part.modelRoot)
        {
            int count=0,ordinal=0;
            foreach(var other in part.modelRoot.GetComponentsInChildren<PlacedObject>(true))
            {
                if(other==part.modelRoot || other.modelRoot!=part.modelRoot || other.GetDisplayName()!=name) continue;
                count++;
                if(other==part) ordinal=count;
            }
            if(count>1) name+=" ("+ordinal+")";
        }
        return name;
    }
    static string NodeLabel(PlacedObject part)=>PartName(part)+(ImportedModelParts.IsGroup(part)?"（グループ全体）":"");
    // Short form for fields: "Front_Nat1_Left — 自動車".
    public static string DisplayLabel(PlacedObject part)
    {
        if(!part) return "";
        string name=NodeLabel(part);
        return part.modelRoot?name+" — "+part.modelRoot.GetDisplayName():name;
    }
    // Full form for hover captions: "自動車 › Wheel › Front_Nat1_Left".
    public static string PathLabel(PlacedObject part)
    {
        if(!part) return "";
        var names=new List<string>();
        for(var node=part.transform;node!=null;node=node.parent)
        {
            var placed=node.GetComponent<PlacedObject>();
            if(placed) names.Insert(0,placed==part?NodeLabel(placed):placed.GetDisplayName());
        }
        return string.Join(" › ",names);
    }
    static int Natural(string a,string b)
    {
        int i=0,j=0;
        while(i<a.Length && j<b.Length)
        {
            if(char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si=i,sj=j;
                while(i<a.Length && char.IsDigit(a[i])) i++;
                while(j<b.Length && char.IsDigit(b[j])) j++;
                string na=a.Substring(si,i-si).TrimStart('0'),nb=b.Substring(sj,j-sj).TrimStart('0');
                if(na.Length!=nb.Length) return na.Length.CompareTo(nb.Length);
                int number=string.CompareOrdinal(na,nb);
                if(number!=0) return number;
            }
            else
            {
                int letter=char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
                if(letter!=0) return letter;
                i++;j++;
            }
        }
        return (a.Length-i).CompareTo(b.Length-j);
    }

    // suggestedId: the part selected on the placement screen, offered once at the top while the field is empty (never filled in by itself).
    public void Show(PlacedObject[] objects,RectTransform anchor,Action<string> choose,Action eyedropper,string currentId=null,string excludedId=null,string suggestedId=null,string fieldLabel=null) {
        // A second click on the field that opened the window closes it (the press already closed it; do not reopen on release).
        if(!IsOpen && anchor==this.anchor && Time.unscaledTime-closedOnAnchorAt<0.8f) {closedOnAnchorAt=-10;return;}
        ClearPreview();
        this.anchor=anchor;
        this.choose=choose;this.eyedropper=eyedropper;this.currentId=currentId;this.excludedId=excludedId;this.suggestedId=suggestedId;
        all=objects;
        BuildTree();
        expanded.Clear();forcedClosed.Clear();
        // Open the path to the present target so it is visible without searching.
        var current=all.FirstOrDefault(o=>o.Id==currentId);
        for(var node=current?current.transform.parent:null;node!=null;node=node.parent)
        {
            var placed=node.GetComponent<PlacedObject>();
            if(placed && children.ContainsKey(placed)) expanded.Add(placed);
        }
        // With nothing set yet, the top groups start open: an opened group next to closed ones shows how the list works.
        if(!current)
        {
            var groups=roots.Where(r=>children.ContainsKey(r)).ToList();
            if(groups.Sum(g=>children[g].Count)<=40) foreach(var g in groups) expanded.Add(g);
        }
        EnsureWindow();
        title.text="「"+(string.IsNullOrEmpty(fieldLabel)?"対象":fieldLabel)+"」を選ぶ";
        search.SetTextWithoutNotify("");
        menu.SetActive(true);menu.transform.SetAsLastSibling();
        PlaceWindow(anchor);
        keyIndex=-1;
        Rebuild(true);
        if(current) ScrollTo(navRows.FirstOrDefault(r=>r.tree && r.candidate==current),true);
        search.Select();search.ActivateInputField();
    }

    // ---- Window: placement, move and resize ----
    RectTransform MenuRect=>(RectTransform)menu.transform;
    // Window edges in the menu's top-down coordinates (x right, y down from the top).
    void PlaceWindow(RectTransform anchor)
    {
        var area=MenuRect.rect;
        Rect window;
        if(savedWindow==null && PlayerPrefs.HasKey(WindowKey))
        {
            var parts=PlayerPrefs.GetString(WindowKey).Split(',');
            if(parts.Length==4 && parts.All(p=>float.TryParse(p,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out _)))
            {
                var v=parts.Select(p=>float.Parse(p,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                savedWindow=new Rect(v[0],v[1],v[2],v[3]);
            }
        }
        if(savedWindow!=null) window=savedWindow.Value;
        else
        {
            // First time: just left of the field (the inspector is on the right), so the 3D view keeps most of its room.
            var corners=new Vector3[4];
            anchor.GetWorldCorners(corners);
            var topLeft=MenuRect.InverseTransformPoint(corners[1]);
            var topRight=MenuRect.InverseTransformPoint(corners[2]);
            float width=DefaultWidth, height=Mathf.Min(DefaultHeight,area.height-2*Margin);
            float left=topLeft.x-area.xMin-12-width;
            if(left<Margin) left=topRight.x-area.xMin+12;
            float top=area.yMax-topLeft.y-TitleHeight;
            window=new Rect(left,top,width,height);
        }
        ApplyWindow(window,true);
    }
    void ApplyWindow(Rect window,bool move)
    {
        var area=MenuRect.rect;
        float maxWidth=area.width-2*Margin, maxHeight=area.height-2*Margin;
        float left=window.xMin, top=window.yMin, right=window.xMax, bottom=window.yMax;
        if(move)
        {
            float width=Mathf.Clamp(right-left,MinWidth,maxWidth), height=Mathf.Clamp(bottom-top,MinHeight,maxHeight);
            left=Mathf.Clamp(left,Margin,area.width-Margin-width);top=Mathf.Clamp(top,Margin,area.height-Margin-height);
            right=left+width;bottom=top+height;
        }
        else
        {
            left=Mathf.Max(left,Margin);top=Mathf.Max(top,Margin);
            right=Mathf.Min(right,area.width-Margin);bottom=Mathf.Min(bottom,area.height-Margin);
        }
        panel.anchorMin=panel.anchorMax=panel.pivot=new Vector2(0,1);
        panel.anchoredPosition=new Vector2(left,-top);
        panel.sizeDelta=new Vector2(right-left,bottom-top);
        savedWindow=new Rect(left,top,right-left,bottom-top);
    }
    Rect CurrentWindow=>new Rect(panel.anchoredPosition.x,-panel.anchoredPosition.y,panel.sizeDelta.x,panel.sizeDelta.y);
    // side (0,0) moves the window; otherwise x/y say which edge follows the pointer (y 1 = top edge).
    internal void DragWindow(Vector2 side,PointerEventData data)
    {
        var camera=data.pressEventCamera;
        if(!RectTransformUtility.ScreenPointToLocalPointInRectangle(MenuRect,data.position,camera,out var now) ||
           !RectTransformUtility.ScreenPointToLocalPointInRectangle(MenuRect,data.position-data.delta,camera,out var before)) return;
        float dx=now.x-before.x, dy=-(now.y-before.y);
        var w=CurrentWindow;
        float left=w.xMin, top=w.yMin, right=w.xMax, bottom=w.yMax;
        if(side==Vector2.zero) {ApplyWindow(new Rect(left+dx,top+dy,w.width,w.height),true);return;}
        if(side.x<0) left=Mathf.Min(left+dx,right-MinWidth);
        if(side.x>0) right=Mathf.Max(right+dx,left+MinWidth);
        if(side.y>0) top=Mathf.Min(top+dy,bottom-MinHeight);
        if(side.y<0) bottom=Mathf.Max(bottom+dy,top+MinHeight);
        ApplyWindow(Rect.MinMaxRect(left,top,right,bottom),false);
    }
    internal void SaveWindow()
    {
        var w=CurrentWindow;
        PlayerPrefs.SetString(WindowKey,string.Join(",",new[]{w.x,w.y,w.width,w.height}.Select(v=>v.ToString("0.#",System.Globalization.CultureInfo.InvariantCulture))));
        PlayerPrefs.Save();
    }

    // Built once at run time around the prefab's panel: title bar, close button, search, tools, resize edges.
    void EnsureWindow()
    {
        EnsureSearch();
        if(windowBuilt) return;
        windowBuilt=true;
        // No full-screen backdrop: the 3D view stays usable for the camera; a click outside closes the window (LateUpdate).
        dismiss.gameObject.SetActive(false);
        var background=panel.GetComponent<SkillSyncRoundedGraphic>();
        if(background) {background.borderColor=new Color32(150,163,182,255);background.borderWidth=1;}
        content.anchorMin=new Vector2(0,1);content.anchorMax=new Vector2(1,1);content.pivot=new Vector2(0,1);
        content.sizeDelta=new Vector2(0,content.sizeDelta.y);content.anchoredPosition=Vector2.zero;
        var scroll=panel.GetComponent<UnityEngine.UI.ScrollRect>();
        if(scroll) scroll.scrollSensitivity=RowHeight*1.5f;

        // Title bar: dragging it moves the window.
        Color32 barColor=new Color32(241,245,250,255);
        var bar=Child("TitleBar",panel,new Vector2(0,1),new Vector2(1,1),new Vector2(1,-TitleHeight),new Vector2(-1,-1));
        // Rounded at the top like the window; the lower half is squared off by a plain strip.
        var barFill=Child("SquareBottom",bar,Vector2.zero,new Vector2(1,.5f),Vector2.zero,Vector2.zero);
        var fill=barFill.gameObject.AddComponent<UnityEngine.UI.Image>();fill.color=barColor;fill.raycastTarget=false;
        var barImage=bar.gameObject.AddComponent<SkillSyncRoundedGraphic>();barImage.color=barColor;barImage.borderWidth=0;barImage.radius=7;
        bar.gameObject.AddComponent<SkillSyncPickerWindowHandle>().Bind(this,Vector2.zero);
        var divider=Child("Divider",bar,new Vector2(0,0),new Vector2(1,0),new Vector2(0,0),new Vector2(0,1));
        divider.gameObject.AddComponent<UnityEngine.UI.Image>().color=Line;
        divider.GetComponent<UnityEngine.UI.Image>().raycastTarget=false;
        title=Label("Title",bar,15,Ink,FontStyles.Bold);
        title.rectTransform.offsetMin=new Vector2(14,0);title.rectTransform.offsetMax=new Vector2(-48,0);
        var close=SmallButton("Close",bar,"×",18,()=>Close());
        var closeRect=(RectTransform)close.transform;
        closeRect.anchorMin=closeRect.anchorMax=closeRect.pivot=new Vector2(1,.5f);
        closeRect.anchoredPosition=new Vector2(-6,0);closeRect.sizeDelta=new Vector2(32,32);
        // The 3D pick is a button of its own beside the search; it closes the window and waits for a click in the 3D view.
        float searchTop=TitleHeight+8;
        var pick=SmallButton("PickInView",panel,"画面から直接選ぶ",13,()=>{var start=eyedropper;Close();start?.Invoke();});
        var pickRect=(RectTransform)pick.transform;
        pickRect.anchorMin=pickRect.anchorMax=pickRect.pivot=new Vector2(1,1);
        pickRect.anchoredPosition=new Vector2(-8,-searchTop);pickRect.sizeDelta=new Vector2(PickWidth,SearchHeight);
        var pickBackground=pick.GetComponent<SkillSyncRoundedGraphic>();
        pickBackground.color=Blue;pickBackground.borderColor=Blue;pickBackground.radius=8;
        var pickColors=pick.colors;pickColors.normalColor=Color.white;pickColors.highlightedColor=new Color(.85f,.9f,1f);pickColors.pressedColor=new Color(.7f,.8f,1f);pickColors.selectedColor=Color.white;pick.colors=pickColors;
        var pickText=pick.GetComponentInChildren<TMP_Text>();
        pickText.color=Color.white;pickText.fontStyle=FontStyles.Bold;
        pickText.enableAutoSizing=true;pickText.fontSizeMin=10;pickText.fontSizeMax=13;

        // Under the search: the match count.
        float toolsTop=TitleHeight+8+SearchHeight+6;
        var tools=Child("Tools",panel,new Vector2(0,1),new Vector2(1,1),new Vector2(8,-(toolsTop+ToolsHeight)),new Vector2(-8,-toolsTop));
        count=Label("Count",tools,12,Muted,FontStyles.Normal);
        count.alignment=TextAlignmentOptions.MidlineRight;
        count.rectTransform.offsetMin=new Vector2(4,0);count.rectTransform.offsetMax=new Vector2(-4,0);
        count.overflowMode=TextOverflowModes.Ellipsis;

        // Resize from every edge and corner; the bottom-right corner also shows a grip.
        const float edge=6, corner=16;
        void Handle(string name,Vector2 side,Vector2 min,Vector2 max,Vector2 offsetMin,Vector2 offsetMax)
        {
            var r=Child(name,panel,min,max,offsetMin,offsetMax);
            var image=r.gameObject.AddComponent<UnityEngine.UI.Image>();image.color=Color.clear;
            r.gameObject.AddComponent<SkillSyncPickerWindowHandle>().Bind(this,side);
        }
        Handle("ResizeLeft",new Vector2(-1,0),new Vector2(0,0),new Vector2(0,1),new Vector2(-edge,corner),new Vector2(edge,-corner));
        Handle("ResizeRight",new Vector2(1,0),new Vector2(1,0),new Vector2(1,1),new Vector2(-edge,corner),new Vector2(edge,-corner));
        Handle("ResizeTop",new Vector2(0,1),new Vector2(0,1),new Vector2(1,1),new Vector2(corner,-edge),new Vector2(-corner,edge));
        Handle("ResizeBottom",new Vector2(0,-1),new Vector2(0,0),new Vector2(1,0),new Vector2(corner,-edge),new Vector2(-corner,edge));
        Handle("ResizeTopLeft",new Vector2(-1,1),new Vector2(0,1),new Vector2(0,1),new Vector2(-edge,-corner),new Vector2(corner,edge));
        Handle("ResizeTopRight",new Vector2(1,1),new Vector2(1,1),new Vector2(1,1),new Vector2(-corner,-corner),new Vector2(edge,edge));
        Handle("ResizeBottomLeft",new Vector2(-1,-1),new Vector2(0,0),new Vector2(0,0),new Vector2(-edge,-edge),new Vector2(corner,corner));
        Handle("ResizeBottomRight",new Vector2(1,-1),new Vector2(1,0),new Vector2(1,0),new Vector2(-corner-6,-edge),new Vector2(edge,corner+6));
        var grip=panel.Find("ResizeBottomRight");
        for(int column=0;column<3;column++) for(int row=0;column+row<3;row++)
        {
            var dot=Child("Dot",grip,new Vector2(1,0),new Vector2(1,0),Vector2.zero,Vector2.zero);
            dot.pivot=new Vector2(1,0);dot.sizeDelta=new Vector2(3,3);
            dot.anchoredPosition=new Vector2(-edge-4-column*5,edge+4+row*5);
            var image=dot.gameObject.AddComponent<UnityEngine.UI.Image>();image.color=Muted;image.raycastTarget=false;
        }
    }
    static RectTransform Child(string name,Transform parent,Vector2 anchorMin,Vector2 anchorMax,Vector2 offsetMin,Vector2 offsetMax)
    {
        var r=(RectTransform)new GameObject(name,typeof(RectTransform)).transform;
        r.SetParent(parent,false);
        r.anchorMin=anchorMin;r.anchorMax=anchorMax;r.pivot=new Vector2(.5f,.5f);
        r.offsetMin=offsetMin;r.offsetMax=offsetMax;
        return r;
    }
    TMP_Text Label(string name,Transform parent,float size,Color color,FontStyles style)
    {
        var text=new GameObject(name,typeof(RectTransform),typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        text.transform.SetParent(parent,false);
        text.rectTransform.anchorMin=Vector2.zero;text.rectTransform.anchorMax=Vector2.one;
        text.rectTransform.offsetMin=text.rectTransform.offsetMax=Vector2.zero;
        text.font=instruction.font;text.fontSharedMaterial=instruction.fontSharedMaterial;
        text.fontSize=size;text.color=color;text.fontStyle=style;
        text.alignment=TextAlignmentOptions.MidlineLeft;text.richText=false;text.raycastTarget=false;
        text.textWrappingMode=TextWrappingModes.NoWrap;text.overflowMode=TextOverflowModes.Ellipsis;
        return text;
    }
    UnityEngine.UI.Button SmallButton(string name,Transform parent,string caption,float size,Action click)
    {
        var r=Child(name,parent,Vector2.zero,Vector2.zero,Vector2.zero,Vector2.zero);
        var background=r.gameObject.AddComponent<SkillSyncRoundedGraphic>();
        background.color=Color.white;background.borderColor=Line;background.borderWidth=1;background.radius=6;
        var button=r.gameObject.AddComponent<UnityEngine.UI.Button>();button.targetGraphic=background;
        var colors=button.colors;colors.highlightedColor=new Color32(234,242,255,255);colors.pressedColor=new Color32(210,226,250,255);colors.selectedColor=Color.white;button.colors=colors;
        var text=Label("Label",r,size,Ink,FontStyles.Normal);
        text.alignment=TextAlignmentOptions.Midline;text.text=caption;
        button.onClick.AddListener(()=>click());
        return button;
    }
    void AddTip(GameObject target,string text)
    {
        var tip=target.GetComponent<SkillSyncHoverTip>();
        if(!tip) tip=target.AddComponent<SkillSyncHoverTip>();
        tip.text=text;tip.font=instruction.font;
    }

    void Update()
    {
        if(!IsOpen) return;
#if ENABLE_LEGACY_INPUT_MANAGER
        if(!string.IsNullOrEmpty(Input.compositionString)) compositionFrame=Time.frameCount;
#endif
        // Keys that belong to the IME (choosing a conversion) never move the list.
        if(Time.frameCount-compositionFrame<=2) return;
        int step=VerticalKey();
        if(step!=0 && navRows.Count>0)
        {
            int next=keyIndex<0?(step>0?0:navRows.Count-1):Mathf.Clamp(keyIndex+step,0,navRows.Count-1);
            SetKeyIndex(next);
        }
        else if(keyIndex>=0 && keyIndex<navRows.Count && ConfirmPressedThisFrame())
        {
            var row=navRows[keyIndex];
            Close();row.action();
        }
    }
    // A press anywhere outside the window closes it. LateUpdate: the controller has already used a press on a part in the 3D view.
    void LateUpdate()
    {
        if(!IsOpen || !EditInput.LeftPressedThisFrame() || OverPanel(EditInput.MousePosition)) return;
        if(anchor && RectTransformUtility.RectangleContainsScreenPoint(anchor,EditInput.MousePosition)) closedOnAnchorAt=Time.unscaledTime;
        Close();
    }
    static int VerticalKey()
    {
#if ENABLE_LEGACY_INPUT_MANAGER
        return Input.GetKeyDown(KeyCode.DownArrow)?1:Input.GetKeyDown(KeyCode.UpArrow)?-1:0;
#elif ENABLE_INPUT_SYSTEM
        var keyboard=Keyboard.current;
        if(keyboard==null) return 0;
        return keyboard.downArrowKey.wasPressedThisFrame?1:keyboard.upArrowKey.wasPressedThisFrame?-1:0;
#else
        return 0;
#endif
    }
    void SetKeyIndex(int index)
    {
        if(keyIndex>=0 && keyIndex<navRows.Count) Paint(navRows[keyIndex],false);
        keyIndex=index;
        if(index<0 || index>=navRows.Count) return;
        var row=navRows[index];
        Paint(row,true);
        ShowCandidate(row.candidate,true);ScrollTo(row,false);
    }
    static void Paint(NavRow row,bool focused)
    {
        if(!row.background) return;
        row.background.color=focused?new Color32(240,245,255,255):row.color;
        row.background.borderColor=focused?Blue:row.border;
        row.background.borderWidth=focused?2:row.borderWidth;
        row.background.SetVerticesDirty();
    }
    // Brings the row of a part into view: centred when the window opens, only as far as needed while moving with ↑↓.
    void ScrollTo(NavRow row,bool centre)
    {
        if(row==null) return;
        UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(content);
        var viewport=(RectTransform)content.parent;
        var rect=(RectTransform)row.button.transform;
        var corners=new Vector3[4];
        rect.GetWorldCorners(corners);
        float top=-content.InverseTransformPoint(corners[1]).y, bottom=-content.InverseTransformPoint(corners[0]).y;
        float view=viewport.rect.height, offset=content.anchoredPosition.y;
        if(centre) offset=top-view*.5f+RowHeight*.5f;
        else if(top<offset) offset=top;
        else if(bottom>offset+view) offset=bottom-view;
        content.anchoredPosition=new Vector2(content.anchoredPosition.x,Mathf.Clamp(offset,0,Mathf.Max(0,content.rect.height-view)));
    }

    void BuildTree()
    {
        children.Clear();roots.Clear();labels.Clear();
        var set=new HashSet<PlacedObject>(all);
        // Same-name parts of one model are numbered once per model, not once per row.
        var ordinals=new Dictionary<PlacedObject,Dictionary<PlacedObject,string>>();
        foreach(var o in all)
        {
            string name=o.GetDisplayName();
            if(o.modelRoot)
            {
                if(!ordinals.TryGetValue(o.modelRoot,out var map))
                {
                    map=new Dictionary<PlacedObject,string>();
                    var seen=new Dictionary<string,int>();
                    var parts=o.modelRoot.GetComponentsInChildren<PlacedObject>(true).Where(p=>p!=o.modelRoot && p.modelRoot==o.modelRoot).ToList();
                    var counts=parts.GroupBy(p=>p.GetDisplayName()).ToDictionary(g=>g.Key,g=>g.Count());
                    foreach(var p in parts)
                    {
                        string n=p.GetDisplayName();
                        seen[n]=seen.TryGetValue(n,out int c)?c+1:1;
                        map[p]=counts[n]>1?n+" ("+seen[n]+")":n;
                    }
                    ordinals[o.modelRoot]=map;
                }
                if(map.TryGetValue(o,out var numbered)) name=numbered;
            }
            labels[o]=name+(ImportedModelParts.IsGroup(o)?"（グループ全体）":"");
        }
        foreach(var o in all)
        {
            PlacedObject parent=null;
            for(var node=o.transform.parent;node!=null && parent==null;node=node.parent)
            {
                var placed=node.GetComponent<PlacedObject>();
                if(placed && set.Contains(placed)) parent=placed;
            }
            if(parent==null) {roots.Add(o);continue;}
            if(!children.TryGetValue(parent,out var list)) children[parent]=list=new List<PlacedObject>();
            list.Add(o);
        }
        // A group whose only content is another group (a model's wrapper node) lists that group's parts directly,
        // so the same thing is not offered twice.
        foreach(var parent in children.Keys.ToList())
        {
            if(!children.TryGetValue(parent,out var list)) continue;
            while(list.Count==1 && children.TryGetValue(list[0],out var inner) && inner.Count>0) {children.Remove(list[0]);list=inner;}
            children[parent]=list;
        }
        roots.Sort((a,b)=>Natural(labels[a],labels[b]));
        foreach(var list in children.Values) list.Sort((a,b)=>Natural(labels[a],labels[b]));
    }

    void EnsureSearch()
    {
        var viewport=(RectTransform)content.parent;
        viewport.anchorMin=Vector2.zero;viewport.anchorMax=Vector2.one;
        viewport.offsetMin=new Vector2(6,10);viewport.offsetMax=new Vector2(-6,-(TitleHeight+8+SearchHeight+6+ToolsHeight+6));
        if(search) return;
        var go=new GameObject("Search",typeof(RectTransform),typeof(SkillSyncRoundedGraphic));
        go.SetActive(false);
        go.transform.SetParent(panel,false);
        var rect=(RectTransform)go.transform;
        rect.anchorMin=new Vector2(0,1);rect.anchorMax=new Vector2(1,1);rect.pivot=new Vector2(.5f,1);
        rect.offsetMin=new Vector2(8,-(TitleHeight+8+SearchHeight));rect.offsetMax=new Vector2(-(8+PickWidth+8),-(TitleHeight+8));
        var background=go.GetComponent<SkillSyncRoundedGraphic>();
        background.color=Color.white;background.borderColor=Line;background.radius=8;
        var area=new GameObject("TextArea",typeof(RectTransform),typeof(UnityEngine.UI.RectMask2D));
        area.transform.SetParent(rect,false);
        var areaRect=(RectTransform)area.transform;
        areaRect.anchorMin=Vector2.zero;areaRect.anchorMax=Vector2.one;
        areaRect.offsetMin=new Vector2(12,0);areaRect.offsetMax=new Vector2(-12,0);
        TMP_Text Text(string name,string value,Color color,FontStyles style)
        {
            var text=new GameObject(name,typeof(RectTransform),typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            text.transform.SetParent(areaRect,false);
            text.rectTransform.anchorMin=Vector2.zero;text.rectTransform.anchorMax=Vector2.one;
            text.rectTransform.offsetMin=text.rectTransform.offsetMax=Vector2.zero;
            text.font=instruction.font;text.fontSharedMaterial=instruction.fontSharedMaterial;
            text.fontSize=15;text.color=color;text.fontStyle=style;text.text=value;
            text.alignment=TextAlignmentOptions.MidlineLeft;text.richText=false;text.raycastTarget=false;
            text.textWrappingMode=TextWrappingModes.NoWrap;
            return text;
        }
        var placeholder=Text("Placeholder","名前で探す（例：ナット）",new Color32(128,142,160,255),FontStyles.Normal);
        var input=Text("Text","",Ink,FontStyles.Normal);
        search=go.AddComponent<TMP_InputField>();
        search.textViewport=areaRect;search.textComponent=input;search.placeholder=placeholder;
        search.targetGraphic=background;search.lineType=TMP_InputField.LineType.SingleLine;
        search.onFocusSelectAll=false;
        // The text shows tags as typed (richText off), so the field must not wrap the IME composition in <u>…</u>.
        search.richText=false;
        search.onValueChanged.AddListener(_=>{forcedClosed.Clear();keyIndex=-1;Rebuild(true);});
        go.SetActive(true);
    }

    bool Matches(PlacedObject o,string term)=>labels[o].IndexOf(term,StringComparison.CurrentCultureIgnoreCase)>=0;

    void Rebuild(bool resetScroll)
    {
        float scrollY=content.anchoredPosition.y;
        foreach(var row in rows) {row.SetActive(false);Destroy(row);}
        rows.Clear();
        PlacedObject keyed=keyIndex>=0 && keyIndex<navRows.Count?navRows[keyIndex].candidate:null;
        navRows.Clear();keyIndex=-1;
        string term=search?search.text.Trim():"";
        var keep=new HashSet<PlacedObject>();
        var searchOpen=new HashSet<PlacedObject>();
        if(term.Length>0)
            foreach(var o in all)
            {
                if(!Matches(o,term)) continue;
                keep.Add(o);
                // A hit stays visible together with the path above it.
                for(var node=o.transform.parent;node!=null;node=node.parent)
                {
                    var placed=node.GetComponent<PlacedObject>();
                    if(placed && children.ContainsKey(placed) && labels.ContainsKey(placed)) {keep.Add(placed);searchOpen.Add(placed);}
                }
            }
        var suggested=term.Length==0 && string.IsNullOrEmpty(currentId) && !string.IsNullOrEmpty(suggestedId) && suggestedId!=excludedId?all.FirstOrDefault(o=>o.Id==suggestedId):null;
        if(suggested && labels.TryGetValue(suggested,out var suggestedLabel))
        {
            string id=suggested.Id;
            AddRow("選択中の部品：「"+suggestedLabel+"」",0,null,false,false,false,()=>choose(id),suggested,null,true);
        }
        int shown=0, matched=0;
        void Emit(PlacedObject o,int depth)
        {
            if(term.Length>0 && !keep.Contains(o)) return;
            bool has=children.TryGetValue(o,out var kids) && kids.Count>0;
            bool open=has && (expanded.Contains(o) || (term.Length>0 && searchOpen.Contains(o))) && !forcedClosed.Contains(o);
            bool excluded=o.Id==excludedId && !string.IsNullOrEmpty(excludedId);
            var id=o.Id;
            bool hit=term.Length>0 && Matches(o,term);
            if(hit) matched++;
            AddRow(labels[o]+(excluded?"（もう一方の対象）":""),depth,has?(open?"open":"closed"):null,o.Id==currentId,excluded,true,
                excluded?null:(Action)(()=>choose(id)),o,has?(Action)(()=>Toggle(o,open)):null,false,hit?term:null,has?kids.Count:0);
            shown++;
            if(open) foreach(var child in kids) Emit(child,depth+1);
        }
        foreach(var root in roots) Emit(root,0);
        if(shown==0) AddRow("「"+term+"」に一致する部品はありません",0,null,false,true,false,null,null);
        if(count) count.text=term.Length>0?"一致 "+matched+" 件":all.Length+" 個の部品";
        UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(content);
        var viewport=(RectTransform)content.parent;
        content.anchoredPosition=new Vector2(0,resetScroll?0:Mathf.Clamp(scrollY,0,Mathf.Max(0,content.rect.height-viewport.rect.height)));
        // Opening or closing a group keeps the ↑↓ position on the same part.
        if(keyed) {int again=navRows.FindIndex(r=>r.candidate==keyed);if(again>=0) {keyIndex=again;Paint(navRows[again],true);}}
    }

    // The matching part of a name stands out; everything else is shown literally.
    static string Highlight(string label,string term)
    {
        int at=label.IndexOf(term,StringComparison.CurrentCultureIgnoreCase);
        if(at<0) return null;
        string Plain(string value)=>value.Length==0?"":"<noparse>"+value+"</noparse>";
        return Plain(label.Substring(0,at))+"<mark=#FFC83D66><b>"+Plain(label.Substring(at,term.Length))+"</b></mark>"+Plain(label.Substring(at+term.Length));
    }

    static void Stretch(RectTransform rect,float left,float right)
    {
        rect.anchorMin=Vector2.zero;rect.anchorMax=Vector2.one;rect.pivot=new Vector2(0,.5f);
        rect.offsetMin=new Vector2(left,0);rect.offsetMax=new Vector2(-right,0);
    }
    void Toggle(PlacedObject o,bool wasOpen)
    {
        toggled=o;toggledFrom=wasOpen?-90:0; // the chevron of the rebuilt row turns from its old direction
        if(wasOpen) {expanded.Remove(o);forcedClosed.Add(o);}
        else {forcedClosed.Remove(o);expanded.Add(o);}
        Rebuild(false);
        FocusSearch(); // ↑↓ keep working in the list (and never reach the 3D view)
    }

    PlacedObject toggled;
    float toggledFrom;
    static readonly Color32 GuideLine=new Color32(214,221,232,255), LeafDot=new Color32(170,182,200,255),
        ExpanderClosed=new Color32(226,237,255,255), ExpanderBorder=new Color32(160,192,240,255);
    // state: "open" / "closed" for a group, null for a single part.
    void AddRow(string label,int depth,string state,bool current,bool disabled,bool indentLeaf,Action action,PlacedObject candidate,Action toggle=null,bool accent=false,string highlight=null,int childCount=0)
    {
        var row=Instantiate(template,content);row.gameObject.SetActive(true);
        rows.Add(row.gameObject);
        var layout=row.GetComponent<UnityEngine.UI.LayoutElement>();
        if(layout) layout.preferredHeight=RowHeight;
        float iconX=6+depth*Indent;
        float left=indentLeaf?iconX+Expander+8:12;
        var text=row.GetComponentInChildren<TMP_Text>();
        string marked=highlight!=null?Highlight(label,highlight):null;
        text.richText=marked!=null;
        text.text=marked??label;
        text.color=disabled?Muted:accent?Blue:Ink;
        // Tree rows keep room on the right for the 見る button shown on hover.
        Stretch(text.rectTransform,left,candidate && indentLeaf?LookWidth+12+(childCount>0?BadgeWidth+6:0):8);
        text.fontStyle=!disabled && depth==0 && indentLeaf?FontStyles.Bold:FontStyles.Normal;
        var background=row.GetComponent<SkillSyncRoundedGraphic>();
        if(background)
        {
            background.color=current?BlueSoft:Color.white;
            background.borderColor=current?Blue:Color.clear;
            background.borderWidth=current?1:0;
            background.radius=6;
        }
        row.interactable=!disabled && action!=null;
        if(action!=null) row.onClick.AddListener(()=>{Close();action();});
        if(action!=null && candidate) navRows.Add(new NavRow{button=row,background=background,color=background?background.color:Color.white,
            border=background?background.borderColor:Color.clear,borderWidth=background?background.borderWidth:0,candidate=candidate,action=action,tree=indentLeaf});
        GameObject look=null;
        if(candidate && indentLeaf) look=LookButton(row.transform,candidate);
        if(candidate) row.gameObject.AddComponent<SkillSyncObjectCandidateItem>().Bind(this,candidate,look);
        if(!indentLeaf) return;
        // Guide lines down from each enclosing group's button show what is inside what.
        for(int level=0;level<depth;level++)
        {
            var guide=Child("Guide",row.transform,new Vector2(0,0),new Vector2(0,1),Vector2.zero,Vector2.zero);
            guide.pivot=new Vector2(.5f,.5f);guide.sizeDelta=new Vector2(1,0);
            guide.anchoredPosition=new Vector2(6+level*Indent+Expander*.5f,0);
            var line=guide.gameObject.AddComponent<UnityEngine.UI.Image>();line.color=GuideLine;line.raycastTarget=false;
        }
        var slot=Child(state!=null?"Expander":"Leaf",row.transform,new Vector2(0,.5f),new Vector2(0,.5f),Vector2.zero,Vector2.zero);
        slot.pivot=new Vector2(0,.5f);slot.anchoredPosition=new Vector2(iconX,0);
        if(state==null)
        {
            // A single part: a small dot where a group has its button, so every row starts the same way.
            slot.anchoredPosition=new Vector2(iconX+Expander*.5f-3,0);slot.sizeDelta=new Vector2(6,6);
            var dot=slot.gameObject.AddComponent<SkillSyncRoundedGraphic>();
            dot.color=LeafDot;dot.borderWidth=0;dot.radius=3;dot.raycastTarget=false;
            return;
        }
        // A group: a button that looks pressable (tinted, bordered) with a chevron, right = closed, down = open
        // (the common tree convention); open groups are filled so open and closed differ at a glance.
        bool open=state=="open";
        if(open)
        {
            var stub=Child("Guide",row.transform,new Vector2(0,0),new Vector2(0,.5f),Vector2.zero,Vector2.zero);
            stub.pivot=new Vector2(.5f,.5f);stub.sizeDelta=new Vector2(1,0);stub.anchoredPosition=new Vector2(iconX+Expander*.5f,0);
            var line=stub.gameObject.AddComponent<UnityEngine.UI.Image>();line.color=GuideLine;line.raycastTarget=false;
            stub.SetAsFirstSibling();
        }
        slot.sizeDelta=new Vector2(Expander,Expander);
        var chip=slot.gameObject.AddComponent<SkillSyncRoundedGraphic>();
        chip.color=open?Blue:ExpanderClosed;chip.borderColor=open?Blue:ExpanderBorder;chip.borderWidth=1;chip.radius=6;
        var button=slot.gameObject.AddComponent<UnityEngine.UI.Button>();button.targetGraphic=chip;
        var colors=button.colors;colors.highlightedColor=new Color(.82f,.88f,1f);colors.pressedColor=new Color(.65f,.75f,.95f);colors.selectedColor=Color.white;button.colors=colors;
        button.onClick.AddListener(()=>toggle());
        var mark=Child("Chevron",slot,new Vector2(.5f,.5f),new Vector2(.5f,.5f),Vector2.zero,Vector2.zero);
        mark.sizeDelta=new Vector2(10,10);
        var chevron=mark.gameObject.AddComponent<SkillSyncChevron>();
        chevron.color=open?Color.white:(Color)Blue;chevron.raycastTarget=false;
        chevron.Turn(candidate==toggled?toggledFrom:open?-90:0,open?-90:0);
        if(candidate==toggled) toggled=null;
        // How many parts are inside, like a folder's count.
        var badge=Child("Count",row.transform,new Vector2(1,.5f),new Vector2(1,.5f),Vector2.zero,Vector2.zero);
        badge.pivot=new Vector2(1,.5f);badge.anchoredPosition=new Vector2(-(LookWidth+12),0);badge.sizeDelta=new Vector2(BadgeWidth,20);
        var pill=badge.gameObject.AddComponent<SkillSyncRoundedGraphic>();
        pill.color=new Color32(238,241,246,255);pill.borderWidth=0;pill.radius=10;pill.raycastTarget=false;
        var number=Label("Number",badge,12,Muted,FontStyles.Bold);
        number.alignment=TextAlignmentOptions.Midline;number.text=childCount.ToString();
    }

    // Turns the camera to the part without choosing it, so a small or hidden part can be checked before it is set.
    GameObject LookButton(Transform row,PlacedObject candidate)
    {
        var button=SmallButton("Look",row,"見る",12,()=>
        {
            var camera=FindFirstObjectByType<EditorCameraController>();
            if(camera!=null && camera.FocusObject(candidate)) ShowCandidate(candidate,true);
            FocusSearch();
        });
        var rect=(RectTransform)button.transform;
        rect.anchorMin=rect.anchorMax=rect.pivot=new Vector2(1,.5f);
        rect.anchoredPosition=new Vector2(-6,0);rect.sizeDelta=new Vector2(LookWidth,RowHeight-8);
        AddTip(button.gameObject,"視点をこの部品に合わせる");
        button.gameObject.SetActive(false);
        return button.gameObject;
    }

    // ---- 3D view picking banner ----
    void LayoutBanner()
    {
        var banner=(RectTransform)instruction.transform.parent;
        // Bottom centre of the 3D view: notices appear at the top, so they never cover the banner.
        banner.anchorMin=banner.anchorMax=banner.pivot=new Vector2(.5f,0);
        banner.anchoredPosition=new Vector2(0,16);
        banner.sizeDelta=new Vector2(800,64);
        instruction.rectTransform.anchoredPosition=new Vector2(14,0);
        instruction.rectTransform.sizeDelta=new Vector2(660,64);
        instruction.textWrappingMode=TextWrappingModes.Normal;
        instruction.overflowMode=TextOverflowModes.Ellipsis;
        void Place(UnityEngine.UI.Button button,float x,float width)
        {
            var rect=(RectTransform)button.transform;
            rect.anchoredPosition=new Vector2(x,-15);rect.sizeDelta=new Vector2(width,34);
            var caption=button.GetComponentInChildren<TMP_Text>(true).rectTransform;
            caption.anchorMin=Vector2.zero;caption.anchorMax=Vector2.one;
            caption.offsetMin=new Vector2(6,0);caption.offsetMax=new Vector2(-6,0);
        }
        Place(cancel,682,112);
        cancel.GetComponentInChildren<TMP_Text>(true).text="終える（Esc）";
    }

    void UpdateBanner()
    {
        LayoutBanner();
        if(Provisional)
        {
            bool whole=ImportedModelParts.IsGroup(Provisional);
            instruction.text="対象にしました：「"+DisplayLabel(Provisional)+"」\n"+(whole?
                "もう一度クリックすると1段内側の部品に変わります。3D画面の外をクリックすると終わります。":"別の部品をクリックすると選び直せます。3D画面の外をクリックすると終わります。");
        }
        else instruction.text="対象をクリックすると、そのまま設定されます。\nクリックするたびに1段ずつ内側の部品へ進みます。3D画面の外をクリックすると終わります。";
    }

    public void SetPicking(string target) {
        if(picking.activeSelf!=(target!=null)) ClearPreview();
        picking.SetActive(target!=null);
        if(target==null) {SetProvisional(null);return;}
        UpdateBanner();
        picking.transform.SetAsLastSibling();
    }
    // The provisional pick keeps its own (blue) outline while the pointer previews other candidates (orange).
    public void SetProvisional(PlacedObject candidate)
    {
        if(Provisional==candidate && (candidate==null || provisionalPreview)) {if(picking.activeSelf) UpdateBanner();return;}
        Provisional=candidate;
        if(!candidate) {if(provisionalPreview) provisionalPreview.Clear();}
        else
        {
            if(!provisionalPreview) provisionalPreview=gameObject.AddComponent<ObjectCandidatePreview>();
            provisionalPreview.ShowSelection(new[]{candidate});
        }
        if(picking.activeSelf) UpdateBanner();
    }
    public void ShowCandidate(PlacedObject candidate) => ShowCandidate(candidate,false);
    // emphasized: from the list, where the eye is away from the 3D view (pulsing fill, frame, name beside the part).
    public void ShowCandidate(PlacedObject candidate,bool emphasized)
    {
        if(!candidate) {ClearPreview();return;}
        if(!preview) preview=gameObject.AddComponent<ObjectCandidatePreview>();
        if(emphasized) preview.ShowEmphasized(candidate,PathLabel(candidate),instruction.font);
        else preview.Show(candidate,PathLabel(candidate),instruction.font);
    }
    public void ClearPreview() {if(preview) preview.Clear();}
    void OnDisable() {ClearPreview();if(provisionalPreview) provisionalPreview.Clear();Provisional=null;}
}

public sealed class SkillSyncObjectCandidateItem : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    SkillSyncObjectPicker picker;
    PlacedObject candidate;
    GameObject look;
    public void Bind(SkillSyncObjectPicker owner,PlacedObject target,GameObject lookButton=null) {picker=owner;candidate=target;look=lookButton;}
    public void OnPointerEnter(PointerEventData data) {if(picker) picker.ShowCandidate(candidate,true);if(look) look.SetActive(true);}
    public void OnPointerExit(PointerEventData data) {if(picker) picker.ClearPreview();if(look) look.SetActive(false);}
    void OnDisable() {if(picker) picker.ClearPreview();}
}

// Title bar (side 0,0) moves the target window; edges and corners resize it. The place is remembered.
public sealed class SkillSyncPickerWindowHandle : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    SkillSyncObjectPicker picker;
    Vector2 side;
    public void Bind(SkillSyncObjectPicker owner,Vector2 edge) {picker=owner;side=edge;}
    public void OnBeginDrag(PointerEventData data) {}
    public void OnDrag(PointerEventData data) {if(picker) picker.DragWindow(side,data);}
    public void OnEndDrag(PointerEventData data) {if(picker) picker.SaveWindow();}
}

// A stroked chevron pointing right; turned -90° it points down. Turn() animates the change of direction.
public sealed class SkillSyncChevron : UnityEngine.UI.MaskableGraphic
{
    public float thickness = 2.2f;
    float from, to, started = -1;
    public void Turn(float fromAngle, float toAngle)
    {
        from = fromAngle; to = toAngle; started = Time.unscaledTime;
        rectTransform.localEulerAngles = new Vector3(0, 0, from);
    }
    void Update()
    {
        if (started < 0) return;
        float t = Mathf.Clamp01((Time.unscaledTime - started) / 0.15f);
        rectTransform.localEulerAngles = new Vector3(0, 0, Mathf.Lerp(from, to, 1 - (1 - t) * (1 - t)));
        if (t >= 1) started = -1;
    }
    protected override void OnPopulateMesh(UnityEngine.UI.VertexHelper vh)
    {
        vh.Clear();
        var r = GetPixelAdjustedRect();
        float w = r.width * .32f, h = r.height * .5f;
        var c = r.center + new Vector2(w * .5f, 0);
        Segment(vh, c + new Vector2(-w, h), c);
        Segment(vh, c, c + new Vector2(-w, -h));
    }
    void Segment(UnityEngine.UI.VertexHelper vh, Vector2 a, Vector2 b)
    {
        var d = (b - a).normalized;
        var n = new Vector2(-d.y, d.x) * thickness * .5f;
        a -= d * thickness * .35f; b += d * thickness * .35f; // overlap at the tip so the corner is closed
        int i = vh.currentVertCount;
        vh.AddVert(a - n, color, Vector2.zero); vh.AddVert(a + n, color, Vector2.zero);
        vh.AddVert(b + n, color, Vector2.zero); vh.AddVert(b - n, color, Vector2.zero);
        vh.AddTriangle(i, i + 1, i + 2); vh.AddTriangle(i, i + 2, i + 3);
    }
}
