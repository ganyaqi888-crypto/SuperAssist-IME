import {Odr} from './index.js';
onmessage=async ({data})=>{
 let doc;
 try{
  const odr=await Odr.load();
  doc=odr.open(new Uint8Array(data.bytes),{
   name:data.name,embedImages:true,allowExternalContent:false,editable:false,
   pageLayout:odr.enums.HtmlPageLayout.continuous,viewportMode:odr.enums.HtmlViewportMode.fit_width,
   viewportWidth:data.width,lazyLayout:false,textDocumentPagination:false,
   textDocumentPageBreaks:false,textDocumentPageBorders:false,
   keyboardNavigation:false,keyboardShortcuts:false,spreadsheetGrid:false,
   spreadsheetLimit:{rows:2000,columns:100},spreadsheetCellLimit:30000
  });
  const views=doc.listViews();
  const out=doc.render(0);
  if(out.html.length>24*1024*1024)throw Error('文档排版结果过大');
  postMessage({html:out.html,truncated:views.some(v=>v.sheetCut&&(v.sheetCut.renderedRows<v.sheetCut.contentRows||v.sheetCut.renderedColumns<v.sheetCut.contentColumns))});
 }catch(e){postMessage({error:e.name==='WrongPassword'?'此文档需要密码，暂不支持内置预览':'此文档暂时无法排版预览。可将原文件交给兼容应用查看。'});}
 finally{if(doc)doc.close();}
};
