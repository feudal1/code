#include "StdAfx.h"
#include "CreateEnts.h"
#include "dbapserv.h"
#include "dbsymtb.h"
#include "dbents.h"
#include "gearc2d.h"
#include "dbmtext.h"


CCreateEnts::CCreateEnts(void)
{
}


CCreateEnts::~CCreateEnts(void)
{
}

CRxDbObjectId CCreateEnts::AddToModelSpace(CRxDbEntity *pEnt)
{
	// 获得指向块表的指针
	CRxDbBlockTable *pBlockTable;
	crxdbHostApplicationServices()->workingDatabase()->getSymbolTable(pBlockTable, CRxDb::kForRead);


	// 获得指向特定的块表记录（模型空间）的指针
	CRxDbBlockTableRecord *pBlockTableRecord;
	pBlockTable->getAt(CRXDB_MODEL_SPACE, pBlockTableRecord,CRxDb::kForWrite);

	// 将AcDbLine类的对象添加到块表记录中
	CRxDbObjectId lineId;
	pBlockTableRecord->appendAcDbEntity(lineId, pEnt);


	// 关闭图形数据库的各种对象
	pBlockTable->close();
	pBlockTableRecord->close();
	pEnt->close();

	return lineId;
}
//创建文字对象
CRxDbObjectId CCreateEnts::CreateText(const CRxGePoint3d& ptInsert,const CxCHAR* text, CRxDbObjectId style,double height, double rotation)
{
	CRxDbText *pText = new CRxDbText(ptInsert, text, style, height,rotation);
	return CCreateEnts::AddToModelSpace(pText);
}


//添加多行文字
CRxDbObjectId CCreateEnts::CreateMText(const CRxGePoint3d& ptInsert,const CxCHAR* text,
	CRxDbObjectId style,double height, double width)
{
	CRxDbMText *pMText = new CRxDbMText();
	// 设置多行文字的特性
	pMText->setTextStyle(style);
	pMText->setContents(text);
	pMText->setLocation(ptInsert);
	pMText->setTextHeight(height);
	pMText->setWidth(width);
	return CCreateEnts::AddToModelSpace(pMText);
}